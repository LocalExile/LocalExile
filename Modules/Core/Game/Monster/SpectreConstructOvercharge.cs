using GameServer.Core;

public static partial class Game
{
    const int SpectreOverchargeEffect = 9712, SpectreOverchargeRadius = 60;
    const ushort SpectreOverchargeBuff = 1645;
    const int SpectreOverchargeDamagePct = 100, SpectreOverchargeSpeedPct = 30;
    // GE[9712] is server-side GEAL with a 15 s cooldown; retail measurements put Overcharge at ~8 s.
    const double SpectreOverchargeSeconds = 8;

    sealed record SpectreOvercharge(GameArea Area, double Until, (uint Id, SpawnedMonster Body)[] Recipients);
    static readonly RuleTable<GolemState.Golem, SpectreOvercharge> SpectreOvercharges = new();
    static readonly RuleTable<SpawnedMonster, Dictionary<uint, (GolemState.Golem Source, double Until)>> SpectreOverchargeRecipients = new();
    static HashSet<int> SpectreConstructRows = [];

    static void LoadSpectreConstructs()
    {
        var tags = ClientTables.TableOrEmpty("Tags");
        int? construct = tags.Where(row => row.Text("Id") == "construct").Select(row => (int?)row.Index).FirstOrDefault();
        SpectreConstructRows = construct is not int tag ? [] : ClientTables.TableOrEmpty("MonsterVarieties")
            .Where(row => row.Ints("TagsKeys").Contains(tag)).Select(row => row.Index).ToHashSet();
    }

    static bool CanReceiveSpectreOvercharge(uint id, SpawnedMonster monster, GolemState.Golem caster,
        (int X, int Y) center, double now) =>
        id != caster.Id && !monster.Hostile && !monster.Dead && monster.Life > 0
        && monster.Variety is { } variety && SpectreConstructRows.Contains(variety.Row)
        && Dist(monster.Walk.Position(now), center) <= SpectreOverchargeRadius;

    static bool TryReserveSpectreOverchargeLocked(Player player, GolemState.Golem caster, (int X, int Y) center, double now)
    {
        if (caster.Monster.Variety?.Row is not (10238 or 10239)
            || caster.Abilities.FirstOrDefault(a => a.Effect == SpectreOverchargeEffect && GolemReady(caster, a, now)) is not { } effect)
            return false;
        bool hasRecipient = false;
        foreach (var entry in player.Area.MonstersNear(center, SpectreOverchargeRadius))
            if (CanReceiveSpectreOvercharge(entry.Key, entry.Value, caster, center, now)) { hasRecipient = true; break; }
        if (!hasRecipient) return false;
        GolemReserveLocked(player, caster, effect, 0, null, center, now);
        return true;
    }

    static bool ActivateSpectreOverchargeLocked(Player player, GolemState.Golem caster, GolemState.Ability ability, double now)
    {
        if (caster.Definition.Kind != "Spectre" || ability.Effect != SpectreOverchargeEffect) return false;
        var center = caster.Monster.Walk.Position(now);
        var area = player.Area;
        var recipients = area.MonstersNear(center, SpectreOverchargeRadius)
            .Where(p => CanReceiveSpectreOvercharge(p.Key, p.Value, caster, center, now))
            .Select(p => (Id: p.Key, Body: p.Value)).ToArray();
        if (recipients.Length == 0) return true;
        ClearSpectreOvercharge(caster);
        var grant = new SpectreOvercharge(area, now + SpectreOverchargeSeconds, recipients);
        SpectreOvercharges.Add(caster, grant);
        foreach (var (id, body) in grant.Recipients)
        {
            SpectreOverchargeRecipients.GetOrCreateValue(body)[caster.Id] = (caster, grant.Until);
            area.Buffs.Set(id, new(SpectreOverchargeBuff, caster.Id,
                Values: [SpectreOverchargeDamagePct, SpectreOverchargeSpeedPct],
                U68: Buff.Seconds(SpectreOverchargeSeconds)));
        }
        area.Timers.After(area.Frame, (long)Math.Ceiling(SpectreOverchargeSeconds / FrameSeconds), _ =>
        {
            if (SpectreOvercharges.TryGetValue(caster, out var current) && ReferenceEquals(current, grant)) ClearSpectreOvercharge(caster);
        }, owner: new EntityId(caster.Id), source: CombatLifetime);
        return true;
    }

    static void ClearSpectreOvercharge(GolemState.Golem caster)
    {
        if (!SpectreOvercharges.TryGetValue(caster, out var grant)) return;
        SpectreOvercharges.Remove(caster);
        foreach (var (id, body) in grant.Recipients)
        {
            grant.Area.Buffs.Clear(id, SpectreOverchargeBuff, caster.Id);
            if (SpectreOverchargeRecipients.TryGetValue(body, out var sources) && sources.Remove(caster.Id) && sources.Count == 0)
                SpectreOverchargeRecipients.Remove(body);
        }
    }

    static bool HasSpectreOvercharge(SpawnedMonster body, double now)
    {
        if (!SpectreOverchargeRecipients.TryGetValue(body, out var sources)) return false;
        foreach (var (source, until) in sources.Values)
            if (now < until && !source.Monster.Dead && source.Monster.Life > 0) return true;
        return false;
    }

    static void RetireSpectreOvercharges(Action<GameArea, Action> inArea)
    {
        foreach (var (source, grant) in SpectreOvercharges)
            inArea(grant.Area, () =>
            {
                foreach (var (id, _) in grant.Recipients)
                    grant.Area.Buffs.Clear(id, SpectreOverchargeBuff, source.Id);
            });
        RetireSpectreUtilityBuffs(inArea);
    }

    const ushort ArenaMasterEnrageBuff = 1463, PaleSeraphimScourgeBuff = 1933, HulkingPhysAsExtraLightningBuff = 2402;
    const int SpectreUtilityBuffRadius = 60;
    const double ArenaMasterEnrageSeconds = 4, ArenaMasterEnrageCooldown = 12;
    const double HulkingLightningSeconds = 8, HulkingLightningCooldown = 12;
    const double PaleSeraphimStabWebCooldown = 6, PaleSeraphimSkyStabCooldown = 8, PaleSeraphimScourgeSeconds = 3;
    const string PaleSeraphimScourgeKey = "spectre_pale_seraphim_scourge";
    static readonly object ArenaMasterBuffOwner = new(), HulkingLightningBuffOwner = new();
    static readonly Dictionary<uint, int> ArenaMasterEnrageStats = new()
    {
        [Stat.AttackSpeedPlusPct] = 20,
        [Stat.BaseCastSpeedPlusPct] = 20,
        [Stat.BaseMovementVelocityPlusPct] = 20,
        [Stat.DamagePlusPct] = 20,
    };
    static readonly Dictionary<uint, int> HulkingLightningStats = new()
    {
        [Stat.PhysicalDamagePctToAddAsLightning] = 30,
    };
    static readonly Dictionary<uint, int> PaleSeraphimScourgeStats = new()
    {
        [Stat.BaseDamageTakenPlusPct] = 15,
        [Stat.ActionSpeedMinusPct] = 15,
    };

    sealed class TimedAreaBuffTrack
    {
        public readonly Dictionary<(uint EntityId, ushort Row), (double Until, uint Caster, object Owner)> Active = [];
    }
    sealed record PaleSeraphimDebuff(GameArea Area, uint Id, uint Caster, double Until);
    static readonly RuleTable<GameArea, TimedAreaBuffTrack> SpectreTimedBuffs = new();
    static readonly RuleTable<SpawnedMonster, PaleSeraphimDebuff> PaleSeraphimDebuffs = new();

    static bool TryReserveSpectreUtilityBuffLocked(Player player, GolemState.Golem caster, (int X, int Y) center, double now)
    {
        for (int i = 0; i < caster.Abilities.Count; i++)
        {
            var ability = caster.Abilities[i];
            if (ability.Effect is not (ArenaMasterEnrage or HulkingPhysAsExtraLightning or SpectreEmpoweringHowl) || !GolemReady(caster, ability, now))
                continue;
            if (!HasSpectreUtilityBuffRecipient(player, center, now)) continue;
            GolemReserveLocked(player, caster, ability, 0, null, center, now);
            return true;
        }
        return false;
    }

    static bool HasSpectreUtilityBuffRecipient(Player player, (int X, int Y) center, double now)
    {
        foreach (var ally in AreaPlayers(player))
        {
            if (ally.PlayerLife > 0 && Dist(ally.Walk.Position(now), center) <= SpectreUtilityBuffRadius) return true;
            if (ally.Companion is { Monster: { Dead: false, Life: > 0 } compMonster }
                && Dist(compMonster.Walk.Position(now), center) <= SpectreUtilityBuffRadius) return true;
            foreach (var minion in UtilityFighters(ally))
                if (!minion.Monster.Dead && minion.Monster.Life > 0
                    && Dist(minion.Monster.Walk.Position(now), center) <= SpectreUtilityBuffRadius) return true;
        }
        return false;
    }

    static bool ActivateSpectreUtilityBuffLocked(Player player, GolemState.Golem caster, GolemState.Ability ability, double now)
    {
        if (caster.Definition.Kind != "Spectre") return false;
        if (ability.Effect == ArenaMasterEnrage)
        {
            if (ability.Cooldown <= 0)
                GolemStartCooldown(caster, ability with { Cooldown = ArenaMasterEnrageCooldown }, now);
            double seconds = SkillDurationModifiers.Seconds((int)(ArenaMasterEnrageSeconds * 1000),
                key => caster.Monster.Effects[key],
                key => GolemStat(ability.Stats, key) + GolemStat(caster.Own, key), DurationKinds(player, ArenaMasterEnrage));
            if (seconds > 0)
                ApplySpectreAllyBuffLocked(player, caster, ArenaMasterBuffOwner, ArenaMasterEnrageBuff,
                    ArenaMasterEnrageStats, [20, 20, 0, 20, 20], seconds, now);
            return true;
        }
        if (ability.Effect == HulkingPhysAsExtraLightning)
        {
            if (ability.Cooldown <= 0)
                GolemStartCooldown(caster, ability with { Cooldown = HulkingLightningCooldown }, now);
            double seconds = SkillDurationModifiers.Seconds((int)(HulkingLightningSeconds * 1000),
                key => caster.Monster.Effects[key],
                key => GolemStat(ability.Stats, key) + GolemStat(caster.Own, key), DurationKinds(player, HulkingPhysAsExtraLightning));
            if (seconds > 0)
                ApplySpectreAllyBuffLocked(player, caster, HulkingLightningBuffOwner, HulkingPhysAsExtraLightningBuff,
                    HulkingLightningStats, [30], seconds, now);
            return true;
        }
        return false;
    }

    static void ApplySpectreAllyBuffLocked(Player player, GolemState.Golem caster, object ownerKey, ushort buffRow,
        IReadOnlyDictionary<uint, int> stats, uint[] buffValues, double seconds, double now)
    {
        var center = caster.Monster.Walk.Position(now);
        var area = player.Area;
        var track = SpectreTimedBuffs.GetOrCreateValue(area);
        double until = now + seconds;
        long delayFrames = Math.Max(1L, (long)Math.Ceiling(seconds / FrameSeconds));

        void ApplyEntityBuff(uint entityId)
        {
            var entity = new EntityId(entityId);
            var key = (entityId, buffRow);
            if (track.Active.TryGetValue(key, out var prior) && prior.Caster != caster.Id)
                area.Buffs.Clear(entityId, buffRow, prior.Caster);
            track.Active[key] = (until, caster.Id, ownerKey);
            area.SetStatBuff(entity, ownerKey, stats);
            area.Buffs.Set(entityId, new(buffRow, caster.Id, Values: buffValues, U68: Buff.Seconds(seconds)));
            area.Timers.After(area.Frame, delayFrames, _ =>
            {
                if (!track.Active.TryGetValue(key, out var cur) || cur.Until > until) return;
                track.Active.Remove(key);
                area.RemoveStatBuff(entity, ownerKey);
                area.Buffs.Clear(entityId, buffRow, cur.Caster);
            }, owner: entity, source: CombatLifetime);
        }

        foreach (var ally in AreaPlayers(player))
        {
            if (ally.PlayerLife > 0 && Dist(ally.Walk.Position(now), center) <= SpectreUtilityBuffRadius)
                ApplyEntityBuff(ally.Id);
            if (ally.Companion is { EntityId: var compId, Monster: { Dead: false, Life: > 0, Binding: { } compBinding } compMonster }
                && ReferenceEquals(compBinding.Area, area)
                && Dist(compMonster.Walk.Position(now), center) <= SpectreUtilityBuffRadius)
                ApplyEntityBuff(compId);
            foreach (var minion in UtilityFighters(ally))
                if (!minion.Monster.Dead && minion.Monster.Life > 0 && GolemCurrent(ally, minion)
                    && Dist(minion.Monster.Walk.Position(now), center) <= SpectreUtilityBuffRadius)
                    AddMinionStatBuff(ally, minion, ownerKey, buffRow, caster.Id, stats, seconds);
        }
    }

    static void ReleasePaleSeraphimScourgeLocked(Player player, GolemState.Golem fighter, GolemState.Action action, double now)
    {
        var ability = action.Ability;
        if (ability.Cooldown <= 0)
            GolemStartCooldown(fighter, ability with
            {
                Cooldown = ability.Effect == PaleSeraphimStabWeb ? PaleSeraphimStabWebCooldown : PaleSeraphimSkyStabCooldown,
            }, now);
        double radius = Math.Max(ability.Radius, 24);
        int baseMs = GolemStat(ability.Stats, Stat.BaseSkillEffectDuration);
        if (baseMs <= 0) baseMs = (int)(PaleSeraphimScourgeSeconds * 1000);
        double seconds = SkillDurationModifiers.Seconds(baseMs, key => fighter.Monster.Effects[key],
            key => GolemStat(ability.Stats, key) + GolemStat(fighter.Own, key), DurationKinds(player, ability.Effect));
        var center = action.Aim;
        var area = player.Area;
        bool damages = HasPositiveDamage(ability.Attack.Damage);
        foreach (var (enemyId, enemy) in area.MonstersNear(center, radius + 8).ToArray())
        {
            if (enemy is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                || Dist(enemy.Walk.Position(now), center) > radius + LivingCollision.Size(enemy)) continue;
            if (damages) GolemHitLocked(player, fighter, ability, enemyId, enemy, now);
            if (seconds > 0 && !enemy.Dead && enemy.Life > 0)
                ApplyPaleSeraphimScourgeLocked(area, fighter.Id, enemyId, enemy, seconds, now);
        }
    }

    static void ApplyPaleSeraphimScourgeLocked(GameArea area, uint casterId, uint enemyId, SpawnedMonster enemy, double seconds, double now)
    {
        double until = now + seconds;
        if (PaleSeraphimDebuffs.TryGetValue(enemy, out var prior) && prior.Caster != casterId)
            prior.Area.Buffs.Clear(prior.Id, PaleSeraphimScourgeBuff, prior.Caster);
        PaleSeraphimDebuffs.AddOrUpdate(enemy, new(area, enemyId, casterId, until));
        enemy.SetTemporaryStats(PaleSeraphimScourgeKey, PaleSeraphimScourgeStats);
        area.Buffs.Set(enemyId, new(PaleSeraphimScourgeBuff, casterId, Values: [15, 15], U68: Buff.Seconds(seconds)));
        area.Timers.After(area.Frame, Math.Max(1L, (long)Math.Ceiling(seconds / FrameSeconds)), _ =>
        {
            if (!PaleSeraphimDebuffs.TryGetValue(enemy, out var cur) || cur.Until > until) return;
            PaleSeraphimDebuffs.Remove(enemy);
            enemy.RemoveTemporaryStats(PaleSeraphimScourgeKey);
            area.Buffs.Clear(enemyId, PaleSeraphimScourgeBuff, cur.Caster);
        }, owner: new EntityId(enemyId), source: CombatLifetime);
    }

    static void RetireSpectreUtilityBuffs(Action<GameArea, Action> inArea)
    {
        foreach (var (area, track) in SpectreTimedBuffs)
            inArea(area, () =>
            {
                foreach (var ((entityId, row), entry) in track.Active)
                {
                    area.RemoveStatBuff(new EntityId(entityId), entry.Owner);
                    area.Buffs.Clear(entityId, row, entry.Caster);
                }
                track.Active.Clear();
            });
        foreach (var (enemy, entry) in PaleSeraphimDebuffs)
            inArea(entry.Area, () =>
            {
                enemy.RemoveTemporaryStats(PaleSeraphimScourgeKey);
                entry.Area.Buffs.Clear(entry.Id, PaleSeraphimScourgeBuff, entry.Caster);
            });
    }
}
