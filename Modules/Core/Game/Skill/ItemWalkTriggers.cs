using GameServer.Core.Projectiles;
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
    // 1007 = death_walk_display_buff (Id2=''), 921 = harbinger_action_speed_aura (Id2=''),
    // 1646 = shattered_shield ('You cannot block and gain no defences from equipped shield...').
    public const ushort DeathWalkBuffRow = 1007;
    public const ushort ArcaneWakeBuffRow = 921;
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
        public double BurningGroundAccrued;
        public double NextUnseenAt;

        public bool Matches(Player owner) => ReferenceEquals(owner.Walk, Walk) && owner.ProjectileEpoch == Epoch;
    }

    static readonly RuleTable<Player, ItemWalkState> ItemWalkStates = new();

    internal static void TickItemWalkTriggersLocked(Player player, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null || player.Paused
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

        var stats = CharacterPlayerStats(player);
        int groundDps = stats.GetValueOrDefault(Stat.EssenceBuffGroundFireDamageToDealPerSecond);
        int groundDurationMs = stats.GetValueOrDefault(Stat.EssenceBuffGroundFireDurationMs);
        bool hasBurningGround = groundDps > 0 && groundDurationMs > 0;
        if (!hasDeathWalk && !hasViolentPace && !hasUnseen && !hasBurningGround)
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

        var observation = state.Walk.ObserveTravel(now);
        bool teleported = state.Observed.Teleports != observation.Teleports;
        double travelled = Math.Max(0, observation.Moving - state.Observed.Moving);
        state.Observed = observation;
        if (hasDeathWalk || hasViolentPace)
        {
            state.Accrued = teleported ? 0 : state.Accrued + travelled;
            if (state.Accrued >= 0.45)
            {
                state.Accrued %= 0.45;
                StepItemWalkTriggersLocked(player, now);
            }
        }
        else state.Accrued = 0;

        state.BurningGroundAccrued = hasBurningGround && !teleported ? state.BurningGroundAccrued + travelled : 0;
        const double groundStepSeconds = 0.15;
        if (state.BurningGroundAccrued >= groundStepSeconds)
        {
            state.BurningGroundAccrued %= groundStepSeconds;
            PlaceEssenceBurningGround(player, stats, groundDps, groundDurationMs / 1000d, now);
        }

        if (hasUnseen && now >= state.NextUnseenAt)
        {
            state.NextUnseenAt = now + 0.5;
            TriggerUnseenStrikeWhilePhasingLocked(player, now);
        }
    }

    static void PlaceEssenceBurningGround(Player player, IReadOnlyDictionary<uint, int> stats,
        int baseDps, double duration, double now)
    {
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        if (DamageStats.Prohibited(DamageType.Fire, Get)) return;
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.FireDamagePlusPct)
            + Get(Stat.ElementalDamagePlusPct) + Get(Stat.DamageOverTimePlusPct) + Get(Stat.FireDamageOverTimePlusPct)
            + Get(Stat.BurnDamagePlusPct) + Get(Stat.AreaDamagePlusPct);
        double dotMultiplier = Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)) / 100d);
        double dps = baseDps * Math.Max(0, 1 + increased / 100d) * dotMultiplier
            * DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal)) * ChargeDamageMore(stats)
            * DamageStats.SkillDotMore(DamageType.Fire, Get);
        var session = ProjectilesFor(player);
        if (session.Active)
        {
            var (x, y) = player.Walk.Position(now);
            session.PlaceDamageGround(new(x, y), radius: 7, duration, DamageType.Fire, dps, ProjectileRuntime.Time(now));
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
        if (bestCorpse is null) return false;

        int lifePct = Math.Max(1, gem.Stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePct, 5));
        int fireFlat = (int)Math.Clamp((long)bestCorpse.MaxLife * lifePct / 100L, 1L, int.MaxValue);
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

    // S-433: UnseenStrike (The Hidden Blade) — fires a weapon attack nova every 0.5 s while Phasing.
    internal static int TriggerUnseenStrikeWhilePhasingLocked(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;

        var playerStats = CharacterPlayerStats(player);
        if (playerStats.GetValueOrDefault(Stat.PhaseThroughObjects) == 0
            && playerStats.GetValueOrDefault(Stat.VirtualPhaseThroughObjects) == 0)
            return 0;

        var skills = SkillsFor(player);
        var origin = player.Walk.Position(now);
        int triggered = 0;
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) != UnseenStrikeEffect) continue;
            var gem = SupportedSkill(player, source.Id);
            if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
            if (ExecuteItemAttackNovaLocked(player, source.Id, gem, UnseenStrikeEffect, originTargetId: 0, origin, now))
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

        var offhand = ItemsOf(player).Items(PlayerInventories.Offhand1).FirstOrDefault();
        int quality = Math.Max(1, (int)(offhand?.Item.Quality ?? 0));
        int minPerQ = Math.Max(1, gem.Stats.GetValueOrDefault(Stat.SpellMinimumBasePhysicalDamagePerShieldQuality, 20));
        int maxPerQ = Math.Max(minPerQ, gem.Stats.GetValueOrDefault(Stat.SpellMaximumBasePhysicalDamagePerShieldQuality, 30));
        int physMin = (int)Math.Clamp((long)minPerQ * quality, 1L, int.MaxValue);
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
        if (ArcaneWakeStates.TryGetValue(player, out _))
        {
            ArcaneWakeStates.Remove(player);
            player.Area?.Buffs.Clear(player.Id, ArcaneWakeBuffRow, player.Id);
            dirty = true;
        }
        if (dirty) MarkPlayerStats(player, PlayerStatStep.Auras);
    }

    internal static void ClearAllItemWalkTriggers()
    {
        foreach (var (player, _) in ItemWalkStates) ClearItemWalkTriggers(player);
        foreach (var (player, _) in ShieldShatterStates) ClearItemWalkTriggers(player);
        foreach (var (player, _) in ArcaneWakeStates) ClearItemWalkTriggers(player);
    }

    // S-428: ArcaneWake (The Flow Untethered / The Torrent's Reclamation) — Slipstream (+10% action speed) after spending 200 mana.
    sealed class ArcaneWakeState
    {
        public long SpentMana;
        public double SlipstreamUntil;
        public int ActionSpeedPct;
    }

    static readonly RuleTable<Player, ArcaneWakeState> ArcaneWakeStates = new();

    /// <summary>Active Slipstream action speed bonus (%) granted by Arcane Wake.</summary>
    public static int ArcaneWakeActionSpeedPct(Player player, double now) =>
        ArcaneWakeStates.TryGetValue(player, out var state) && now < state.SlipstreamUntil
            ? state.ActionSpeedPct
            : 0;

    internal static bool RecordArcaneWakeManaSpentLocked(Player player, uint amount, double now)
    {
        if (amount == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player))
            return false;

        var worn = AllWornGrantedSkillsOf(player);
        bool hasArcaneWake = false;
        for (int i = 0; i < worn.Count; i++)
            if (worn[i].EffectId == ArcaneWakeEffect) { hasArcaneWake = true; break; }
        if (!hasArcaneWake)
        {
            ArcaneWakeStates.Remove(player);
            return false;
        }

        var skills = SkillsFor(player);
        ushort skillId = 0;
        int effect = 0;
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) == ArcaneWakeEffect)
            {
                skillId = source.Id;
                effect = source.Effect;
                break;
            }
        }
        if (skillId == 0)
        {
            ArcaneWakeStates.Remove(player);
            return false;
        }

        var gem = SupportedSkill(player, skillId);
        if (gem.Effect != effect || GemSkillInstanceDisabled(player, gem.Effect, skillId, triggered: true) is not null)
            return false;

        var state = ArcaneWakeStates.GetOrCreateValue(player);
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
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        if (duration <= 0) return false;

        state.ActionSpeedPct = Math.Max(1, gem.Stats.GetValueOrDefault(Stat.CreatedSlipstreamActionSpeedPlusPct, 10));
        state.SlipstreamUntil = now + duration;
        player.Area.Buffs.Set(player.Id, new(ArcaneWakeBuffRow, player.Id, skillId, U68: Buff.Seconds(duration)));
        MarkPlayerStats(player, PlayerStatStep.Auras);

        var origin = player.Walk.Position(now);
        var action = InstanceProtocol.InstantAction(player.Id, skillId, origin.X, origin.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce ArcaneWake triggered"));
        return true;
    }
}
