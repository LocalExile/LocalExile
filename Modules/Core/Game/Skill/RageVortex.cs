using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int RageVortexMinimumRage = 10;

    internal static bool IsRageVortex(string? effect) => effect is "RageVortex" or "RageVortexAltX";

    internal static bool IsRageVortexBerserking(string? effect) => effect == "RageVortexAltX";

    internal static int ActiveRageVortexCount(Player player) =>
        player.ProjectileRuntime is ProjectileSession session ? session.ActiveRageVortices : 0;

    internal static bool TryCreateRageVortexLocked(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem admitted,
        AttackHand hand, SkillCatalog.Unarmed weapon, int? offCritical, (int X, int Y) at, (int X, int Y) aim,
        double attackSeconds, ushort sequence, double now, double radiusMore, double damageMore, RuthlessUse ruthless,
        bool? cryExerted, int? rallyingDamage, int otherWarcries, SkillCriticalRoll critical)
    {
        string? effectId = SkillsFor(player).EffectId(gem.Effect);
        if (!IsRageVortex(effectId)) return false;
        bool berserking = IsRageVortexBerserking(effectId);

        var stats = CharacterPlayerStats(player);
        int Own(uint key) => admitted.Stats.GetValueOrDefault(key);
        var inputs = RageStats.Inputs(player, stats.GetValueOrDefault);
        var rage = player.Rage.Read(now, inputs);
        if (rage.Current < RageVortexMinimumRage || rage.Spendable <= 0) return false;

        int limit = Math.Max(1, Own(Stat.Of("rage_slash_maximum_vortices")));
        var area = SkillAreaStats(player, admitted.Stats, gem.Effect, stats);
        double speedFactor = Math.Max(1.0, 1 + Own(Stat.Of("rage_slash_vortex_attack_speed_+%_final")) / 100d);

        // The storm follows the player's attack speed as it changes, so every hit times the next one. Its gem and supports
        // are the ones it was made with, as for its hits.
        double Cadence() => WeaponStormAttackSeconds(player, gem.Id, hand, admitted) / speedFactor;

        int baseRadius;
        double duration;
        double more = damageMore;
        double baseDrainPerSec = 0;
        double accelPctPerSec = 0;

        if (berserking)
        {
            baseRadius = Own(Stat.ActiveSkillBaseAreaOfEffectRadius) is > 0 and var br ? br : 22;
            duration = double.PositiveInfinity;
            baseDrainPerSec = Math.Max(0.1, Own(Stat.Of("rage_storm_scaling_rage_hundred_times_base_cost")) / 100d);
            accelPctPerSec = Math.Max(0, Own(Stat.Of("rage_storm_scaling_rage_loss_+%_per_second")));
        }
        else
        {
            int sacPct = Own(Stat.Of("rage_slash_sacrifice_rage_%"));
            if (sacPct <= 0) sacPct = 20;
            int sacrificed = Math.Clamp((int)Math.Floor(rage.Current * sacPct / 100d), 1, rage.Spendable);
            if (!player.Rage.Spend(sacrificed, now, inputs)) return false;

            int radiusStep = Own(Stat.Of("rage_slash_radius_+_per_amount_of_rage_sacrificed"));
            int radiusPer = Own(Stat.Of("rage_slash_rage_sacrifice_per_radius_bonus"));
            int extraRadius = radiusPer > 0 ? sacrificed / radiusPer * radiusStep : 0;

            int dmgStep = Own(Stat.Of("rage_slash_damage_+%_final_per_amount_of_rage_sacrificed"));
            int dmgPer = Own(Stat.Of("rage_slash_rage_sacrifice_per_damage_bonus"));
            double sacMore = Math.Max(0, 1 + (dmgPer > 0 ? (sacrificed / dmgPer) * dmgStep : 0) / 100d);
            more *= sacMore;

            baseRadius = (Own(Stat.ActiveSkillBaseAreaOfEffectRadius) is > 0 and var br ? br : 18) + extraRadius;
            duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), stats.GetValueOrDefault, Own,
                DurationKinds(player, gem.Effect));
            if (duration <= 0) return false;
        }

        int radius = Math.Max(1, (int)Math.Round(SkillArea.Radius(baseRadius, key => area.GetValueOrDefault(key), spell: false) * radiusMore));
        var attack = CaptureExertedAreaAttack(player, gem.Id, admitted, hand, weapon, offCritical,
            more, more, berserking ? "rage vortex of berserking" : "rage vortex",
            cryExerted == true, otherWarcries, rallyingDamage, critical);
        ProjectilesFor(player).PlaceRageVortex(gem, attack, at, aim, berserking, limit, radius, sequence, now, Cadence,
            duration, baseDrainPerSec, accelPctPerSec, ruthless, cryExerted, rallyingDamage, otherWarcries,
            initialInterval: attackSeconds * PlayerActionFactor(player) / speedFactor);
        return true;
    }

    public sealed partial class ProjectileSession
    {
        sealed class RageVortexStorm(Visual visual, ProjectileVector origin, ProjectileVector destination, long start,
            long travelTime, long expires, int radius, bool followsPlayer, double startedAt,
            double baseDrainPerSec, double accelPctPerSec, int effect)
        {
            public readonly Visual Visual = visual;
            public readonly int Effect = effect;
            public readonly ProjectileVector Origin = origin;
            public readonly ProjectileVector Destination = destination;
            long motionAt = start;
            public readonly long TravelTime = travelTime;
            public readonly long Expires = expires;
            public readonly int Radius = radius;
            public readonly bool FollowsPlayer = followsPlayer;
            public readonly double StartedAt = startedAt;
            public readonly double BaseDrainPerSec = baseDrainPerSec;
            public readonly double AccelPctPerSec = accelPctPerSec;
            public double LastDrainAt = startedAt;
            public double DrainCarry;
            public bool Slowed { get; private set; }
            double travelled;

            // ActiveSkills specifies when the storm slows; the multiplier is provisional pending a native measurement.
            double MovementFactor => Slowed ? 0.5 : 1;

            double TravelAt(long at) => Math.Min(TravelTime, travelled + Math.Max(0, at - motionAt) * MovementFactor);

            public void SetSlowed(long at, bool value)
            {
                travelled = TravelAt(at);
                motionAt = at;
                Slowed = value;
            }

            public double SecondsRemaining(long at) =>
                (TravelTime - TravelAt(at)) / (MovementFactor * ProjectileRuntime.QuantaPerSecond);

            public (int X, int Y) Position(Player player, long at)
            {
                if (FollowsPlayer) return player.Walk.Position(at / (double)ProjectileRuntime.QuantaPerSecond);
                double progress = TravelTime > 0 ? TravelAt(at) / TravelTime : 0;
                var position = Origin + (Destination - Origin) * progress;
                return ((int)Math.Round(position.X), (int)Math.Round(position.Y));
            }
        }

        List<RageVortexStorm>? rageVortices;
        HashSet<Visual>? rageVortexObjects;

        internal int ActiveRageVortices => rageVortices?.Count ?? 0;

        internal void PlaceRageVortex(
            (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, RetainedAreaAttack attack,
            (int X, int Y) origin, (int X, int Y) aim, bool followsPlayer, int limit, int radius, ushort sequence,
            double now, Func<double> interval, double duration, double baseDrainPerSec, double accelPctPerSec,
            RuthlessUse ruthless, bool? cryExerted, int? rallyingDamage, int otherWarcries = 0, double initialInterval = TickSeconds)
        {
            rageVortices ??= [];
            while (rageVortices.Count >= limit) RemoveRageVortex(rageVortices[0]);

            const double travelPace = 12;
            var destination = origin;
            if (!followsPlayer && aim != origin && double.IsFinite(duration))
            {
                var ray = (Vector(aim) - Vector(origin)).Unit * (duration * travelPace);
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
            long expires = double.IsFinite(duration) ? start + ProjectileRuntime.Time(duration) : long.MaxValue;
            long travelTime = !followsPlayer && destination != origin
                ? ProjectileRuntime.Time(Dist(origin, destination) / travelPace) : 0;
            var storm = new RageVortexStorm(visual, Vector(origin), Vector(destination), start, travelTime, expires,
                radius, followsPlayer, now, baseDrainPerSec, accelPctPerSec, gem.Effect);
            rageVortices.Add(storm);
            (rageVortexObjects ??= []).Add(visual);

            var effect = new EffectObject(origin.X, origin.Y, "Metadata/Effects/Spells/blood_sand_storm/storm_BLOOD.ao")
            {
                Parent = followsPlayer ? Player.Id : 0,
                Flags0 = EffectObject.FixedRotation,
                Scale = radius / 20f,
            };
            Player.TrackProjectileObject(visual.Id);
            Create(visual.Id, () =>
            {
                if (visual.Ended) return null;
                visual.Created = true;
                return InstanceEntities.CreateObject(visual.Id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
            }, wake: true);
            if (travelTime > 0)
            {
                var nearby = new List<EntityId>();
                long movementInterval = Math.Max(1, ProjectileRuntime.Time(0.1));
                UpdateMovement(start, initial: true);

                void UpdateMovement(long when, bool initial = false)
                {
                    if (when >= storm.Expires || storm.SecondsRemaining(when) <= 0) return;
                    var centre = storm.Position(Player, when);
                    double seconds = when / (double)ProjectileRuntime.QuantaPerSecond;
                    var area = Player.Area;
                    nearby.Clear();
                    if (area.Driven)
                        area.Grid.Near(centre, radius + GameArea.WalkSlack, nearby);
                    bool InStorm(SpawnedMonster monster) => monster is
                        { Hostile: true, Dead: false, Life: > 0, WorldHidden: false }
                        && !ArenaHazards.Untargetable(Player, monster)
                        && Dist(centre, monster.Walk.Position(seconds)) <= radius;
                    bool slowed = false;
                    if (area.Driven)
                    {
                        for (int i = 0; i < nearby.Count; i++)
                            if (area.Monsters.TryGetValue(nearby[i].Value, out var monster) && InStorm(monster))
                            {
                                slowed = true;
                                break;
                            }
                    }
                    else
                    {
                        foreach (var monster in area.Monsters.Values)
                            if (InStorm(monster)) { slowed = true; break; }
                    }
                    if (initial || slowed != storm.Slowed)
                    {
                        storm.SetSlowed(when, slowed);
                        float remaining = (float)storm.SecondsRemaining(when);
                        WorldRecords(visual.Id, () => visual.Created && !visual.Ended
                            ? [InstanceProtocol.MoveTo(visual.Id, destination.X, destination.Y, remaining,
                                InstanceProtocol.FollowTerrain)]
                            : null);
                    }
                    ScheduleContact(when + movementInterval, Current, () => UpdateMovement(when + movementInterval));
                }
            }
            if (expires < long.MaxValue)
                Runtime.Schedule(expires, () => RemoveRageVortex(storm));

            double lastInterval = double.IsFinite(initialInterval) && initialInterval > 0
                ? Math.Max(TickSeconds, initialInterval) : TickSeconds;
            SchedulePulse(start + NextInterval());

            bool Current() => Active && !visual.Ended && Player.PlayerLife != 0 && !Player.LeavingArea && !Player.Closed;

            long NextInterval()
            {
                // Without a usable attack time the storm keeps its last rate. Weapon timing is never below a tick.
                if (interval() is var live && double.IsFinite(live) && live > 0) lastInterval = Math.Max(TickSeconds, live);
                return Math.Max(1, ProjectileRuntime.Time(lastInterval));
            }

            void SchedulePulse(long when)
            {
                if (when >= storm.Expires || radius <= 0) return;
                ScheduleContact(when, Current, () =>
                {
                    if (storm.FollowsPlayer && storm.BaseDrainPerSec > 0)
                    {
                        double atSec = when / (double)ProjectileRuntime.QuantaPerSecond;
                        var pStats = CharacterPlayerStats(Player);
                        var rInputs = RageStats.Inputs(Player, pStats.GetValueOrDefault);
                        var currentRage = Player.Rage.Read(atSec, rInputs);
                        if (currentRage.Spendable <= 0)
                        {
                            RemoveRageVortex(storm);
                            return;
                        }
                        double dt = Math.Max(0, atSec - storm.LastDrainAt);
                        if (dt > 0)
                        {
                            double t0 = Math.Max(0, storm.LastDrainAt - storm.StartedAt);
                            double t1 = t0 + dt;
                            double acceleration = storm.AccelPctPerSec / 100d;
                            double drained = storm.BaseDrainPerSec
                                * (AcceleratingRageDrainTime(t1, acceleration) - AcceleratingRageDrainTime(t0, acceleration));
                            storm.LastDrainAt = atSec;
                            storm.DrainCarry += drained;
                            int whole = (int)Math.Floor(storm.DrainCarry + 1e-9);
                            if (whole > 0)
                            {
                                storm.DrainCarry -= whole;
                                int spend = Math.Min(whole, currentRage.Spendable);
                                if (spend > 0) Player.Rage.Spend(spend, atSec, rInputs);
                                if (Player.Rage.Read(atSec, rInputs).Spendable <= 0)
                                {
                                    RemoveRageVortex(storm);
                                    return;
                                }
                            }
                        }
                    }

                    var centre = storm.Position(Player, when);
                    var pulseAttack = storm.FollowsPlayer ? attack with { Weapon = HandWeapon(Player, attack.Hand) } : attack;
                    var hit = AreaSkillHitStrike(Player, gem.Id, gem, centre, centre, immediate: true, sequence,
                        actionToken: null, cooldownUse: null, melee: true, damageMore: 1, excludeMonster: 0,
                        criticalRoll: CaptureSkillCriticalRoll(Player, gem.Id), channelGeneration: null, targetId: 0,
                        repeat: 0, radiusOverride: radius, once: null, repeatDelay: 0, radiusMore: 1, sacrifice: null,
                        swingAt: null, triggeredCurrent: Current, discharge: null, strikeIndex: 0, firstContactAt: null,
                        ruthlessUse: ruthless, priorTargets: null, scaledBlastChaos: 0, singleStrikeTarget: null,
                        onHit: null, scheduledSession: this, cryExerted, prepaidRawExtra: 0, baseChaos: 0, hammer: null,
                        retainedAttack: pulseAttack, rallyingDamage: rallyingDamage, extraOtherWarcries: otherWarcries);
                    if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Rage Vortex hit must not yield.");
                    hit.GetAwaiter().GetResult();
                    if (!Current()) return;
                    SchedulePulse(when + NextInterval());
                });
            }
        }

        void ClearRageVortices()
        {
            if (rageVortexObjects is { } visuals)
                foreach (var visual in visuals.ToArray())
                {
                    visual.Ended = true;
                    PurgeRageVortexObject(visual);
                }
            if (rageVortices is { } active)
                foreach (var storm in active)
                    if (!storm.Visual.Ended)
                    {
                        storm.Visual.Ended = true;
                        PurgeRageVortexObject(storm.Visual);
                    }
            rageVortices = null;
            rageVortexObjects = null;
        }

        void RemoveRageVortex(RageVortexStorm storm)
        {
            var visual = storm.Visual;
            if (visual.Ended) return;
            visual.Ended = true;
            rageVortices?.Remove(storm);
            if (!Active)
            {
                PurgeRageVortexObject(visual);
                return;
            }
            WorldRecords(visual.Id, () =>
            {
                Player.UntrackProjectileObject(visual.Id);
                rageVortexObjects?.Remove(visual);
                return visual.Created ? [InstanceProtocol.RemoveObject(visual.Id)] : null;
            }, remove: true);
        }

        // A leaving session's detach records are skipped, so a kept instance would keep replaying the storm (and, when
        // attached to a Berserking player, a parent that left). Remove it from the area's object records as well.
        void PurgeRageVortexObject(Visual visual)
        {
            Player.UntrackProjectileObject(visual.Id);
            rageVortexObjects?.Remove(visual);
            if (!visual.Created) return;
            var area = Player.Area;
            var remove = InstanceProtocol.RemoveObject(visual.Id);
            string log = $"0x02bd Rage Vortex storm 0x{visual.Id:x} leaves";
            if (area.Owned)
            {
                area.Delta.RemoveSharedObject(visual.Id, remove, log);
                return;
            }
            area.Objects.RecordDirect(visual.Id, remove, AreaDelta.Kind.Remove, Player, log);
            if (area.Driven) area.Defer(a => a.Delta.RemoveSharedObject(visual.Id, remove, log));
        }
    }
}
