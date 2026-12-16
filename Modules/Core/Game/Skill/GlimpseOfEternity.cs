using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string GlimpseOfEternityEffect = "GlimpseOfEternity";
    // BuffDefinitions row 1033 (temporal_anomaly, Stats=['action_speed_-%']).
    public const ushort TemporalAnomalyBuffRow = 1033;

    sealed class TemporalAnomalyDebuffState
    {
        public readonly Dictionary<TemporalAnomalyZone, double> Zones = [];
    }

    sealed class TemporalAnomalyZone
    {
        public required GameArea Area;
        public required uint SourceId;
        public required ushort SkillId;
        public required (int X, int Y) Centre;
        public required int Radius;
        public required int SlowPct;
        public required double StartsAt;
        public required double EndsAt;
        public readonly HashSet<uint> Affected = [];
    }

    static readonly RuleTable<SpawnedMonster, TemporalAnomalyDebuffState> TemporalAnomalyDebuffs = new();
    static volatile bool AnyGlimpseOfEternityActive;

    internal static void ClearAllGlimpseOfEternity() => AnyGlimpseOfEternityActive = false;

    /// <summary>Action speed reduction (%) applied to <paramref name="monster"/> by an active Glimpse of Eternity zone.</summary>
    public static int GlimpseOfEternityActionSlowPct(SpawnedMonster monster, double now)
    {
        if (!AnyGlimpseOfEternityActive || !TemporalAnomalyDebuffs.TryGetValue(monster, out var state)) return 0;
        if (monster.Dead || monster.Life == 0) return 0;
        int slow = 0;
        lock (state.Zones)
            foreach (var (zone, until) in state.Zones)
            {
                if (now >= until) continue;
                double remainingFraction = Math.Clamp((zone.EndsAt - now) / (zone.EndsAt - zone.StartsAt), 0, 1);
                int zoneSlow = (int)Math.Round(zone.SlowPct * remainingFraction, MidpointRounding.AwayFromZero);
                slow = Math.Max(slow, zoneSlow);
            }
        return slow;
    }

    // The Eternity Shroud: "Trigger Level 20 Glimpse of Eternity when Hit" (100% chance, 5000 ms cooldown,
    // 10s Temporal Anomaly bubble with 40% initial action speed reduction).
    static void TriggerGlimpseOfEternityWhenHitLocked(Player player, double now, uint attacker)
    {
        if (attacker == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player))
            return;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { EffectId: GlimpseOfEternityEffect } grant && !IsInactive(player, grant.Host));
        if (source is null) return;

        var gem = SupportedSkill(player, source.Id);
        int chance = gem.Stats.GetValueOrDefault(Stat.CastWhenHitPct);
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
            return;
        if (!RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) return;

        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return;

        var cooldown = CooldownForSkill(player, source.Id);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, source.Id, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return;
            ticket.CommitNativeUse(player, source.Id, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }

        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        int slow = gem.Stats.GetValueOrDefault(Stat.ActionSpeedMinusPct);
        if (duration <= 0 || slow <= 0) return;

        int radius = SkillRadius(player, 24, gem.Stats, spell: true, gem.Effect, playerStats);
        var centre = player.Walk.Position(now);
        SpawnGlimpseOfEternityZoneLocked(player, source.Id, centre, radius, slow, duration, now);

        var action = InstanceProtocol.InstantAction(player.Id, source.Id, centre.X, centre.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Glimpse of Eternity triggered when hit"));
    }

    internal static void SpawnGlimpseOfEternityZoneLocked(Player player, ushort skillId, (int X, int Y) centre,
        int radius, int slowPct, double duration, double now, uint? sourceId = null)
    {
        if (radius <= 0 || slowPct <= 0 || duration <= 0) return;
        var zone = new TemporalAnomalyZone
        {
            Area = player.Area,
            SourceId = sourceId ?? player.Id,
            SkillId = skillId,
            Centre = centre,
            Radius = radius,
            SlowPct = slowPct,
            StartsAt = now,
            EndsAt = now + duration,
        };
        PulseTemporalAnomalyZone(zone, now);
        ScheduleTemporalAnomalyTick(player, zone);
    }

    static void PulseTemporalAnomalyZone(TemporalAnomalyZone zone, double now)
    {
        var inside = new HashSet<uint>();
        double stepUntil = Math.Min(zone.EndsAt, now + 0.35);
        foreach (var (id, monster) in zone.Area.MonstersNear(zone.Centre, zone.Radius))
        {
            if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.OwnerId is not null
                || Dist(monster.Walk.Position(now), zone.Centre) > zone.Radius)
                continue;
            inside.Add(id);
            var state = TemporalAnomalyDebuffs.GetOrCreateValue(monster);
            lock (state.Zones)
            {
                state.Zones[zone] = stepUntil;
                zone.Area.Buffs.Keep(id, new(TemporalAnomalyBuffRow, zone.SourceId, zone.SkillId));
            }
            AnyGlimpseOfEternityActive = true;
        }

        foreach (uint oldId in zone.Affected)
        {
            if (inside.Contains(oldId)) continue;
            RemoveTemporalAnomalyZone(zone, oldId, now);
        }
        zone.Affected.Clear();
        foreach (uint id in inside) zone.Affected.Add(id);
    }

    static void RemoveTemporalAnomalyZone(TemporalAnomalyZone zone, uint id, double now)
    {
        if (zone.Area.Monsters.TryGetValue(id, out var monster) && TemporalAnomalyDebuffs.TryGetValue(monster, out var state))
        {
            lock (state.Zones)
            {
                state.Zones.Remove(zone);
                foreach (var (other, until) in state.Zones)
                    if (other.SourceId == zone.SourceId && now < until) return;
                zone.Area.Buffs.Clear(id, TemporalAnomalyBuffRow, zone.SourceId);
            }
        }
        else
            zone.Area.Buffs.Clear(id, TemporalAnomalyBuffRow, zone.SourceId);
    }

    static void ScheduleTemporalAnomalyTick(Player player, TemporalAnomalyZone zone)
    {
        // The area's timer retires its own zone even if the caster disconnects before the next pulse.
        if (zone.Area.Owned) Schedule(zone.Area);
        else zone.Area.Defer(Schedule);

        void Schedule(GameArea area) => area.Timers.After(area.Frame, AreaDelayFrames(0.25), _ =>
        {
            if (!CurrentGameWork) return;
            double now = area.Time;
            if (now >= zone.EndsAt || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area))
            {
                foreach (uint id in zone.Affected) RemoveTemporalAnomalyZone(zone, id, now);
                zone.Affected.Clear();
                return;
            }
            using (ProjectileMutation(player, advance: false))
                PulseTemporalAnomalyZone(zone, now);
            ScheduleTemporalAnomalyTick(player, zone);
        }, source: CombatLifetime);
    }
}
