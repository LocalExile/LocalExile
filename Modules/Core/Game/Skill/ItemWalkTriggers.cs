using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string ViolentPaceEffect = "ViolentPace";
    public const string DeathWalkEffect = "DeathWalk";
    public const string ArcaneWakeEffect = "ArcaneWake";
    public const string UnseenStrikeEffect = "UnseenStrike";
    public const string ShieldShatterEffect = "ShieldShatter";
    public const string TriggeredStarfallEffect = "TriggeredStarfall";

    // BuffDefinitions rows verified in data/client.db:
    // 1007 = death_walk_display_buff (Id2=''), 800 = ground_haste,
    // 1646 = shattered_shield ('You cannot block and gain no defences from equipped shield...').
    public const ushort DeathWalkBuffRow = 1007;
    public const ushort ArcaneWakeBuffRow = 800;
    public const ushort ShatteredShieldBuffRow = 1646;

    public static bool IsItemWalkOrUtilityTriggerEffect(string? effectId) =>
        effectId is ViolentPaceEffect or DeathWalkEffect or ArcaneWakeEffect
            or UnseenStrikeEffect or ShieldShatterEffect or TriggeredStarfallEffect;

    sealed class ItemWalkState(Player player, double now)
    {
        public readonly PlayerWalk Walk = player.Walk;
        public readonly int Epoch = player.ProjectileEpoch;
        public (double Moving, int Teleports) Observed = player.Walk.ObserveTravel(now);
        public double Accrued;
        public double NextUnseenAt;
        public ushort UnseenSequence;

        public bool Matches(Player owner) => ReferenceEquals(owner.Walk, Walk) && owner.ProjectileEpoch == Epoch;
    }

    static readonly RuleTable<Player, ItemWalkState> ItemWalkStates = new();

    static void TickItemWalkTriggersLocked(Player player, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
            || player.PlayerLife == 0 || InTown(player))
        {
            if (ItemWalkStates.TryGetValue(player, out _))
            {
                ItemWalkStates.Remove(player);
                player.Area?.Buffs.Clear(player.Id, DeathWalkBuffRow, player.Id);
            }
            return;
        }

        var worn = AllWornGrantedSkillsOf(player);
        bool hasDeathWalk = false, hasViolentPace = false, hasUnseen = false;
        for (int i = 0; i < worn.Count; i++)
        {
            if (IsInactive(player, worn[i].Host)) continue;
            switch (worn[i].EffectId)
            {
                case DeathWalkEffect: hasDeathWalk = true; break;
                case ViolentPaceEffect: hasViolentPace = true; break;
                case UnseenStrikeEffect: hasUnseen = true; break;
            }
        }

        if (!hasDeathWalk)
        {
            if (ItemWalkStates.TryGetValue(player, out _))
                player.Area.Buffs.Clear(player.Id, DeathWalkBuffRow, player.Id);
        }
        else
            player.Area.Buffs.Keep(player.Id, new(DeathWalkBuffRow, player.Id));

        if (!hasDeathWalk && !hasViolentPace && !hasUnseen)
        {
            ItemWalkStates.Remove(player);
            return;
        }

        if (!ItemWalkStates.TryGetValue(player, out var state) || !state.Matches(player))
        {
            state = new ItemWalkState(player, now) { NextUnseenAt = now };
            ItemWalkStates.AddOrUpdate(player, state);
            return;
        }

        if (hasDeathWalk || hasViolentPace)
        {
            var obs = state.Walk.ObserveTravel(now);
            state.Accrued = obs.Teleports != state.Observed.Teleports ? 0
                : state.Accrued + Math.Max(0, obs.Moving - state.Observed.Moving);
            state.Observed = obs;
            if (state.Accrued >= 0.45)
            {
                state.Accrued %= 0.45;
                StepItemWalkTriggersLocked(player, now);
            }
        }

        if (hasUnseen && now >= state.NextUnseenAt)
        {
            state.NextUnseenAt = now + 0.5;
            if (TriggerUnseenStrikeWhilePhasingLocked(player, now, state.UnseenSequence) > 0)
                state.UnseenSequence++;
        }
    }

    // S-418 (ViolentPace) & S-426 (DeathWalk): executes one walking footstep pulse for equipped walk-trigger skills.
    internal static int StepItemWalkTriggersLocked(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;

        var skills = SkillsFor(player);
        var origin = player.Walk.Position(now);
        int triggered = 0;
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId) continue;
            if (effectId == ViolentPaceEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                if (ExecuteItemSpellBurstLocked(player, source.Id, gem, effectId, origin, now,
                        extraFireFlat: 0, baseRadius: 18))
                    triggered++;
            }
            else if (effectId == DeathWalkEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                if (ExecuteDeathWalkStepLocked(player, source.Id, gem, origin, now))
                    triggered++;
            }
        }
        return triggered;
    }

    static bool ExecuteDeathWalkStepLocked(Player player, ushort skillId, SupportedGem gem, (int X, int Y) origin, double now)
    {
        var playerStats = CharacterPlayerStats(player);
        int radius = SkillRadius(player, 24, gem.Stats, spell: true, gem.Effect, playerStats);
        var (bestId, bestCorpse) = DeathWalkCorpse(player, origin, radius, now);
        if (bestCorpse is null) return false;

        int fireFlat = DeathWalkCorpseFire(bestCorpse, gem.Stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePct, 5));
        var corpseAt = bestCorpse.Walk.Position(now);
        using (ProjectileMutation(player, advance: false))
        {
            var session = ProjectilesFor(player);
            if (!session.Active) return false;
            if (!ExecuteItemSpellBurstLocked(player, skillId, gem, DeathWalkEffect, corpseAt, now,
                    extraFireFlat: fireFlat, baseRadius: 22))
                return false;
            session.ConsumeSpellCorpse(bestId, bestCorpse, now);
            return true;
        }
    }

    static (uint Id, SpawnedMonster? Corpse) DeathWalkCorpse(Player player, (int X, int Y) origin, int radius, double now)
    {
        uint bestId = 0;
        SpawnedMonster? bestCorpse = null;
        double bestDist = double.MaxValue;
        foreach (var (id, monster) in player.Area.Monsters)
        {
            if (!IsCorpse(monster) || monster.Ailments.Shattered || monster.CorpseConsumed) continue;
            double d = Dist(origin, monster.Walk.Position(now));
            if (d <= radius && d < bestDist)
            {
                bestDist = d;
                bestId = id;
                bestCorpse = monster;
            }
        }
        return (bestId, bestCorpse);
    }

    static int DeathWalkCorpseFire(SpawnedMonster corpse, int lifePct) =>
        (int)Math.Clamp((long)corpse.MaxLife * Math.Max(1, lifePct) / 100L, 1L, int.MaxValue);

    sealed class CompanionDeathWalk((double Moving, int Teleports) observed)
    {
        public (double Moving, int Teleports) Observed = observed;
        public double Accrued;
    }

    static readonly RuleTable<ActiveCompanion, CompanionDeathWalk> CompanionDeathWalkSteps = new();

    public static void TickCompanionDeathWalkLocked(Player player, ActiveCompanion companion, double now)
    {
        var source = companion.Monster;
        int level = source.Effects[Stat.LocalDisplayTriggerDeathWalkOnEquipLevel];
        if (level <= 0 || player.Paused || player.PendingTransfer is not null || InTown(player))
        {
            CompanionDeathWalkSteps.Remove(companion);
            return;
        }
        var observed = source.Walk.ObserveTravel(now);
        var state = CompanionDeathWalkSteps.GetValue(companion, _ => new(observed));
        state.Accrued = state.Observed.Teleports != observed.Teleports ? 0
            : state.Accrued + Math.Max(0, observed.Moving - state.Observed.Moving);
        state.Observed = observed;
        if (state.Accrued < .45) return;
        state.Accrued %= .45;

        var skills = SkillsFor(player);
        int effect = skills.EffectRow(DeathWalkEffect);
        if (effect < 0) return;
        var (id, corpse) = DeathWalkCorpse(player, source.Walk.Position(now), 24, now);
        if (corpse is null) return;
        var stats = skills.EffectStats(effect, level).ToDictionary(pair => pair.Item1, pair => pair.Item2);
        int fire = DeathWalkCorpseFire(corpse, stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePct, 5));
        var at = corpse.Walk.Position(now);
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return;
        session.ConsumeSpellCorpse(id, corpse, now, playerConsumes: false);

        const int radius = 22;
        var attack = new MonsterAttack(0, 0, radius, DamagePacket.Of(DamageType.Fire, fire, fire))
        {
            Spell = true, Secondary = true, Effect = effect,
        };
        foreach (var (targetId, target) in player.Area.MonstersNear(at, radius).ToArray())
            if (Dist(at, target.Walk.Position(now)) <= radius)
                ScriptedAllyHitLocked(player, companion.EntityId, source, targetId, target, attack, now, AreaRng(player),
                    projectile: false, baseCritPermyriad: 0, penetration: default, out _, cannotCrit: true);
    }

    // S-433: UnseenStrike (The Hidden Blade) — fires a weapon attack nova every 0.5 s while Phasing.
    internal static int TriggerUnseenStrikeWhilePhasingLocked(Player player, double now, ushort handSequence = 0)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;

        if (!player.IsPhasing)
        {
            var playerStats = CharacterPlayerStats(player);
            if (playerStats.GetValueOrDefault(Stat.PhaseThroughObjects) == 0
                && playerStats.GetValueOrDefault(Stat.VirtualPhaseThroughObjects) == 0)
                return 0;
        }

        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return 0;

        var skills = SkillsFor(player);
        var origin = player.Walk.Position(now);
        int triggered = 0;
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) != UnseenStrikeEffect) continue;
            var gem = SupportedSkill(player, source.Id);
            if (!gem.RequirementsMet || gem.WornGrant is not { } grant || IsInactive(player, grant.Host)
                || !AllWornGrantedSkillsOf(player).Contains(grant)
                || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;

            const int targetRange = 55;
            var enemy = PlacedSpellTarget(player, origin, targetRange, now).Value;
            (int X, int Y) aim = enemy?.Walk.Position(now) ?? origin;
            if (aim == origin)
            {
                double angle = AreaRng(player).NextDouble() * Math.Tau;
                aim = (origin.X + (int)Math.Round(targetRange * Math.Cos(angle)),
                    origin.Y + (int)Math.Round(targetRange * Math.Sin(angle)));
            }

            ushort sequence = player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff;
            var use = CaptureGemProjectile(player, session, source.Id, source, aim,
                CaptureSkillCriticalRoll(player, source.Id), SelectAttackHand(player, source.Id, handSequence),
                sequence, from: origin, capturedSkill: gem);
            var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y, sequence: sequence,
                flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
            session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce UnseenStrike triggered"));
            session.ReleaseNow(use);
            triggered++;
        }
        return triggered;
    }

    // S-434: ShieldShatter (Shattershard) — explodes on block and temporarily shatters the shield for 4 s.
    sealed class ShieldShatterState
    {
        public double ShatteredUntil;
        public int AddedSpellMinPhysical;
        public int AddedSpellMaxPhysical;
    }

    static readonly RuleTable<Player, ShieldShatterState> ShieldShatterStates = new();

    /// <summary>Whether <paramref name="player"/>'s shield is currently shattered by Shield Shatter.</summary>
    public static bool ShieldShatteredActive(Player player, double now) =>
        ShieldShatterStates.TryGetValue(player, out var state) && now < state.ShatteredUntil;

    internal static bool TriggerShieldShatterOnBlockLocked(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return false;

        if (ShieldShatteredActive(player, now)) return false;
        var worn = AllWornGrantedSkillsOf(player);
        bool hasShatter = false;
        for (int i = 0; i < worn.Count; i++)
            if (worn[i].EffectId == ShieldShatterEffect) { hasShatter = true; break; }
        if (!hasShatter) return false;

        var skills = SkillsFor(player);
        ushort skillId = 0;
        int effect = 0;
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) == ShieldShatterEffect)
            {
                skillId = source.Id;
                effect = source.Effect;
                break;
            }
        }
        if (skillId == 0) return false;

        var gem = SupportedSkill(player, skillId);
        if (gem.Effect != effect || GemSkillInstanceDisabled(player, gem.Effect, skillId, triggered: true) is not null)
            return false;
        int chance = gem.Stats.GetValueOrDefault(Stat.TriggerOnBlockPctChance, 100);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) return false;

        if (gem.WornGrant is not { } grant) return false;
        var shield = ItemsOf(player).EquipmentSnapshot().FirstOrDefault(entry => entry.Item.Id == grant.Host).Item;
        if (shield is null) return false;
        int quality = shield.Item.Quality;
        int minPerQ = Math.Max(1, gem.Stats.GetValueOrDefault(Stat.SpellMinimumBasePhysicalDamagePerShieldQuality, 20));
        int maxPerQ = Math.Max(minPerQ, gem.Stats.GetValueOrDefault(Stat.SpellMaximumBasePhysicalDamagePerShieldQuality, 30));
        int physMin = (int)Math.Clamp((long)minPerQ * quality, 0L, int.MaxValue);
        int physMax = (int)Math.Clamp((long)maxPerQ * quality, physMin, int.MaxValue);

        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(
            gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 4000),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        if (duration <= 0) return false;

        var origin = player.Walk.Position(now);
        if (!ExecuteItemSpellBurstLocked(player, skillId, gem, ShieldShatterEffect, origin, now,
                extraFireFlat: 0, baseRadius: 24, extraPhysicalMin: physMin, extraPhysicalMax: physMax))
            return false;

        duration /= RecipientEffectTime.Rate(1, playerStats.GetValueOrDefault);
        var state = ShieldShatterStates.GetOrCreateValue(player);
        state.ShatteredUntil = now + duration;
        state.AddedSpellMinPhysical = (int)Math.Clamp(
            (long)gem.Stats.GetValueOrDefault(Stat.BuffAddedSpellMinimumBasePhysicalDamagePerShieldQuality, 15) * quality,
            0L, int.MaxValue);
        state.AddedSpellMaxPhysical = (int)Math.Clamp(
            (long)gem.Stats.GetValueOrDefault(Stat.BuffAddedSpellMaximumBasePhysicalDamagePerShieldQuality, 23) * quality,
            state.AddedSpellMinPhysical, int.MaxValue);
        player.Area.Buffs.Set(player.Id, new(ShatteredShieldBuffRow, player.Id, skillId, U68: Buff.Seconds(duration)));
        MarkPlayerStats(player, PlayerStatStep.Auras);
        return true;
    }

    static void ApplyShieldShatterStats(Player player, StatMap stats)
    {
        if (!ShieldShatterStates.TryGetValue(player, out var state)) return;
        if (AreaTime(player) >= state.ShatteredUntil)
        {
            ShieldShatterStates.Remove(player);
            player.Area?.Buffs.Clear(player.Id, ShatteredShieldBuffRow, player.Id);
            return;
        }
        StatsChangeAt(state.ShatteredUntil, () => AreaTime(player));
        stats[Stat.CannotBlockAttacks] = 1;
        stats[Stat.CannotBlockSpells] = 1;
        stats[Stat.GainNoDefencesFromEquippedShield] = 1;
        if (state.AddedSpellMaxPhysical > 0)
        {
            stats[Stat.SpellMinimumAddedPhysicalDamage] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.SpellMinimumAddedPhysicalDamage) + state.AddedSpellMinPhysical);
            stats[Stat.SpellMaximumAddedPhysicalDamage] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.SpellMaximumAddedPhysicalDamage) + state.AddedSpellMaxPhysical);
        }
    }

    internal static void ClearItemWalkTriggers(Player player)
    {
        bool dirty = false;
        if (ItemWalkStates.TryGetValue(player, out _))
        {
            ItemWalkStates.Remove(player);
            player.Area?.Buffs.Clear(player.Id, DeathWalkBuffRow, player.Id);
        }
        if (ShieldShatterStates.TryGetValue(player, out _))
        {
            ShieldShatterStates.Remove(player);
            player.Area?.Buffs.Clear(player.Id, ShatteredShieldBuffRow, player.Id);
            dirty = true;
        }
        if (ArcaneWakeStates.TryGetValue(player, out _)
            || player.FlaskGrounds.Any && player.FlaskGrounds.Grounds.Any(g => g.Kind == FlaskGrounds.Kind.Slipstream))
        {
            ClearArcaneWake(player);
            dirty = true;
        }
        if (dirty) MarkPlayerStats(player, PlayerStatStep.Auras);
    }

    internal static void ClearAllItemWalkTriggers()
    {
        foreach (var (player, _) in ItemWalkStates) ClearItemWalkTriggers(player);
        foreach (var (player, _) in ShieldShatterStates) ClearItemWalkTriggers(player);
        foreach (var (player, _) in ArcaneWakeStates) ClearItemWalkTriggers(player);
        foreach (var (_, owners) in SlipstreamOwners)
            foreach (var (player, _) in owners)
                ClearItemWalkTriggers(player);
    }

    sealed class ArcaneWakeState
    {
        public WornGrantedSkills.Grant? Source;
        public long SpentMana;
    }

    // GroundEffectTypes[9] Haste supplies the base radius and BuffDefinitions[800].
    const int SlipstreamRadius = 4;
    const string SlipstreamMonsterStat = "arcane-wake-slipstream";
    static readonly RuleTable<Player, ArcaneWakeState> ArcaneWakeStates = new();
    static readonly RuleTable<GameArea, ConcurrentDictionary<Player, byte>> SlipstreamOwners = new();

    /// <summary>Strongest Slipstream covering the player's current cell.</summary>
    public static int ArcaneWakeActionSpeedPct(Player player, double now) =>
        player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && player.Area is not null
            ? SlipstreamActionSpeedAt(player, player.Walk.Position(now), now)
            : 0;

    static int SlipstreamActionSpeedAt(Player viewer, (int X, int Y) at, double now)
    {
        int strongest = 0;
        if (!SlipstreamOwners.TryGetValue(viewer.Area, out var owners) || owners.IsEmpty) return 0;
        foreach (var (owner, _) in owners)
            if (!owner.Closed && !owner.LeavingArea && ReferenceEquals(owner.Area, viewer.Area))
                strongest = Math.Max(strongest, owner.FlaskGrounds.SlipstreamAt(at, now));
        return strongest;
    }

    static void SyncSlipstreamZones(Player owner)
    {
        if (owner.Area is not { } area) return;
        var grounds = owner.FlaskGrounds.Grounds.Where(g => g.Kind == FlaskGrounds.Kind.Slipstream).ToArray();
        if (grounds.Length > 0) SlipstreamOwners.GetOrCreateValue(area)[owner] = 0;
        else if (SlipstreamOwners.TryGetValue(area, out var owners)) owners.TryRemove(owner, out _);
        SyncZones(owner, owner.Id, ZoneKind.Slipstreams, grounds.Select(g => (g.Id, g.Radius, (g.X, g.Y))),
            new(id => IsPlayerId(id.Value) || area.Monsters.GetValueOrDefault(id.Value) is { Dead: false, Life: > 0 } ? 0 : null,
                Changed: id => UpdateSlipstreamRecipient(owner, id.Value, AreaTime(owner))));
    }


    internal static double? SlipstreamNextExpiryAt(Player player, double now)
    {
        if (player.Area is not { } area || !SlipstreamOwners.TryGetValue(area, out var owners)) return null;
        double next = double.PositiveInfinity;
        foreach (var (owner, _) in owners)
            if (!owner.Closed && !owner.LeavingArea && ReferenceEquals(owner.Area, area))
                foreach (var ground in owner.FlaskGrounds.Grounds)
                    if (ground.Kind == FlaskGrounds.Kind.Slipstream && ground.Ends > now)
                        next = Math.Min(next, ground.Ends);
        return double.IsFinite(next) ? next : null;
    }

    static void UpdateSlipstreamRecipient(Player owner, uint id, double now)
    {
        int speed;
        if (owner.Area.Monsters.GetValueOrDefault(id) is { } monster)
        {
            speed = monster.Dead || monster.Life == 0 ? 0 : SlipstreamActionSpeedAt(owner, monster.Walk.Position(now), now);
            if (speed == 0) monster.RemoveTemporaryStats(SlipstreamMonsterStat);
            else if (monster.TemporaryStats.GetValueOrDefault(SlipstreamMonsterStat)?.GetValueOrDefault(Stat.ActionSpeedMinusPct) != -speed)
                monster.SetTemporaryStats(SlipstreamMonsterStat, new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = -speed });
        }
        else if ((id == owner.Id ? owner : AreaPlayer(owner, id)) is { } player)
        {
            speed = ArcaneWakeActionSpeedPct(player, now);
            if (!player.Closed && !player.LeavingArea)
            {
                MarkPlayerStats(player, PlayerStatStep.TailCritical);
                RecomputePoolsAndSpeed(player);
                SkillDynamic.MarkChanged(player, SkillDynamicKey.ActionFactor);
            }
        }
        else return;

        if (speed == 0) owner.Area.Buffs.Clear(id, ArcaneWakeBuffRow, id);
        else owner.Area.Buffs.Set(id, new(ArcaneWakeBuffRow, id, Values: [unchecked((uint)-speed)]));
    }

    static void PurgeSlipstreamGroundArt(Player player, GameArea area, List<FlaskGrounds.Ground> grounds)
    {
        if (grounds.Count == 0) return;
        List<uint>? ids = null;
        foreach (var g in grounds)
            if (g.Object is uint obj) (ids ??= []).Add(obj);
        if (ids is null) return;
        if (area.Owned)
        {
            foreach (uint obj in ids)
                area.Delta.RemoveSharedObject(obj, InstanceProtocol.RemoveObject(obj),
                    $"0x02bd remove effect 0x{obj:x} (Slipstream ends)");
            return;
        }
        foreach (uint obj in ids)
            area.Objects.RecordDirect(obj, InstanceProtocol.RemoveObject(obj), AreaDelta.Kind.Remove, player);
        if (area.Driven)
            area.Defer(a =>
            {
                foreach (uint obj in ids)
                    a.Delta.RemoveSharedObject(obj, InstanceProtocol.RemoveObject(obj),
                        $"0x02bd remove effect 0x{obj:x} (Slipstream ends)");
            });
    }

    static void ClearArcaneWake(Player player)
    {
        ArcaneWakeStates.Remove(player);
        var removed = player.FlaskGrounds.Remove(FlaskGrounds.Kind.Slipstream);
        if (player.Area is not { } area) return;
        PurgeSlipstreamGroundArt(player, area, removed);
        SyncSlipstreamZones(player);
        UpdateSlipstreamRecipient(player, player.Id, AreaTime(player));
    }

    static void ReconcileArcaneWakeSource(Player player)
    {
        if (ArcaneWakeStates.TryGetValue(player, out var state) && state.Source is { } source
            && (IsInactive(player, source.Host) || !AllWornGrantedSkillsOf(player).Contains(source)))
        {
            state.Source = null;
            state.SpentMana = 0;
        }
    }

    internal static bool RecordArcaneWakeManaSpentLocked(Player player, uint amount, double now)
    {
        if (amount == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player))
            return false;

        var worn = AllWornGrantedSkillsOf(player);
        var grant = worn.FirstOrDefault(g => g.EffectId == ArcaneWakeEffect && !g.Support && !IsInactive(player, g.Host));
        if (grant.Host == 0)
        {
            if (ArcaneWakeStates.TryGetValue(player, out var old))
            {
                old.Source = null;
                old.SpentMana = 0;
            }
            return false;
        }

        var state = ArcaneWakeStates.GetOrCreateValue(player);
        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active && s.WornGrant == grant);
        if (source is null)
        {
            state.Source = null;
            state.SpentMana = 0;
            return false;
        }
        ushort skillId = source.Id;
        var gem = SupportedSkill(player, skillId);
        if (state.Source != grant)
        {
            state.Source = grant;
            state.SpentMana = 0;
        }
        if (!gem.RequirementsMet || gem.Effect != source.Effect || gem.WornGrant != grant
            || GemSkillInstanceDisabled(player, gem.Effect, skillId, triggered: true) is not null)
        {
            state.SpentMana = 0;
            return false;
        }
        state.SpentMana += amount;
        if (state.SpentMana < 200) return false;

        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        int chance = gem.Stats.GetValueOrDefault(Stat.TriggerAfterSpending200ManaPctChance, 100);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player)))
        {
            state.SpentMana %= 200;
            return false;
        }

        var cooldown = CooldownForSkill(player, skillId);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return false;
            ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }
        state.SpentMana %= 200;

        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(
            gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 8000),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault, DurationKinds(player, gem.Effect));
        if (duration <= 0) return false;

        var origin = player.Walk.Position(now);
        var areaStats = SkillAreaStats(player, gem.Stats, gem.Effect, playerStats);
        int radius = SkillArea.Radius(SlipstreamRadius, areaStats.GetValueOrDefault, spell: true);
        var kind = FlaskGrounds.Kind.Slipstream;
        player.FlaskGrounds.Add(new(kind, origin.X, origin.Y, radius, now + duration,
            QueueGroundArtLocked(player, kind, origin, radius))
        {
            ActionSpeedPct = gem.Stats.GetValueOrDefault(Stat.CreatedSlipstreamActionSpeedPlusPct, 10),
        });
        SyncSlipstreamZones(player);
        UpdateSlipstreamRecipient(player, player.Id, now);
        PresentNearby(player);
        session.Enqueue(() => PublishFlaskChanges(player));
        var action = InstanceProtocol.InstantAction(player.Id, skillId, origin.X, origin.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce ArcaneWake triggered"));
        return true;
    }
}
