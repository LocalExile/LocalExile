using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // A companion's spell block: the base plus the flat gains from attack block, then the Glancing Blows doubling.
    internal static long CompanionSpellBlock(long spellBase, int perFive, long attackBlock, long attackOvercap,
        bool glancing)
    {
        long total = Math.Max(0, ActorScale.Saturate(spellBase
            + SpellBlockFlatGain(attackBlock, perFive, attackOvercap)));
        return glancing ? total * 2 : total;
    }

    /// <summary>
    /// Resolved Luminary Ascendancy bonuses for a player (from allocated passives, <see cref="GameEvents.PlayerStatSources"/>,
    /// or <see cref="GameEvents.Stats"/>). Per retail 3.29.3c/d (<c>ReminderTextPermanentMercenary</c>), all Luminary
    /// passives apply only to permanent mercenaries (<c>is_permanent_mercenary == 1</c>), never temporary mercenaries.
    /// </summary>
    public readonly record struct LuminaryBonuses(
        bool CanHavePermanentFollower,
        int DamageMoreFromLuminaryPct,
        int DamageMorePerUniquePct,
        int DamageIncreasedPct,
        int MaxLifeIncreasedPct,
        int NonCurseAuraEffectPct,
        int TauntOnHitPct,
        int RecoupIfLifeLowerPct,
        int DivertIfLifeHigherPct,
        bool NoDeathOnLinkedMercenaryDeath,
        bool InfiniteLinkDuration,
        int LinkCostMorePct,
        bool GoldenGlory,
        bool CanUseUniqueRing,
        bool CanUseUniqueAmulet,
        bool CanUseUniqueBelt,
        bool CanUseUniqueHelmet,
        bool CanUseUniqueBoots,
        bool CanUseUniqueGloves,
        bool CanUseUniqueWeaponsShieldsAndQuivers)
    {
        /// <summary>Combined final damage multiplier for a permanent mercenary (and its minions):
        /// Noble Blood multiplied by Legendary Arms (+8%/+4% more per equipped unique).</summary>
        public double MercenaryDamageMoreFactor(int equippedUniqueCount) => MercenaryDamageMoreFactor(83, equippedUniqueCount);

        public double MercenaryDamageMoreFactor(int mercenaryLevel, int equippedUniqueCount)
        {
            double luminary = Math.Max(0, 1 + MercenaryDamagePenalty(mercenaryLevel) / 100.0);
            long perUnique = (long)DamageMorePerUniquePct * Math.Max(0, equippedUniqueCount);
            double uniques = Math.Max(0, 1 + perUnique / 100.0);
            return luminary * uniques;
        }

        // 3.29.1 starts the penalty at 45 and caps it at 83. Approximate the unpublished curve linearly.
        public int MercenaryDamagePenalty(int level) =>
            (int)Math.Round(DamageMoreFromLuminaryPct * (Math.Clamp(level - 44, 0, 39) / 39.0));

        /// <summary>Non-curse aura effect multiplier for a permanent mercenary (Bestowed Knighthood: +50% / HM +30%).</summary>
        public double NonCurseAuraEffectFactor => Math.Max(0, 1 + NonCurseAuraEffectPct / 100.0);

        /// <summary>Whether the player's Luminary stats permit a permanent mercenary to equip a Unique in the given
        /// equipment row (1=BodyArmour [always false in 3.29], 2/3=Weapon/Offhand, 4=Helm, 5=Amulet, 6/7/102=Ring,
        /// 8=Gloves, 9=Boots, 10=Belt).</summary>
        public bool CanUseUniqueInSlot(byte equipRow) => equipRow switch
        {
            PlayerInventories.Ring1 or PlayerInventories.Ring2 or PlayerInventories.Ring3 => CanUseUniqueRing,
            PlayerInventories.Amulet => CanUseUniqueAmulet,
            PlayerInventories.Belt => CanUseUniqueBelt,
            PlayerInventories.Helmet => CanUseUniqueHelmet,
            PlayerInventories.Boots => CanUseUniqueBoots,
            PlayerInventories.Gloves => CanUseUniqueGloves,
            PlayerInventories.Weapon1 or PlayerInventories.Offhand1 => CanUseUniqueWeaponsShieldsAndQuivers,
            PlayerInventories.BodyArmour => false, // hardcoded block at 0x142481017 in 3.29.3c/d
            _ => false,
        };
    }

    /// <summary>Reads the player's current Luminary bonuses from the full stat snapshot (identical whether stats come from
    /// allocated Luminary passives, <see cref="GameEvents.PlayerStatSources"/>, or <see cref="GameEvents.Stats"/>).</summary>
    public static LuminaryBonuses LuminaryBonusesOf(Player player) =>
        LuminaryBonusesFrom(PlayerStatValues(player));

    /// <summary>Pure projection of Luminary bonuses from any stat dictionary.</summary>
    public static LuminaryBonuses LuminaryBonusesFrom(IReadOnlyDictionary<uint, int> stats)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        return new(
            CanHavePermanentFollower: Get(Stat.CanHaveActiveMercenaryFollower) > 0,
            DamageMoreFromLuminaryPct: Get(Stat.PermanenetMercenaryDamagePlusPctFinalAndMinionDamagePlusPctFinalFromLuminary),
            DamageMorePerUniquePct: Get(Stat.PermanenetMercenaryDamagePlusPctFinalAndMinionDamagePlusPctFinalPerEquippedUnique),
            DamageIncreasedPct: Get(Stat.PermanenetMercenaryDamagePlusPctAndMinionDamagePlusPct),
            MaxLifeIncreasedPct: Get(Stat.PermanenetMercenaryMaximumLifePlusPctAndMinionMaximumLifePlusPct),
            NonCurseAuraEffectPct: Get(Stat.PermanenetMercenaryNonCurseAuraEffectPlusPct),
            TauntOnHitPct: Get(Stat.PermanenetMercenaryChanceToTauntOnHitPct),
            RecoupIfLifeLowerPct: Get(Stat.PermanenetMercenaryDamageTakenRecoupedAsLifePctIfLifeLowerThanParentsLife),
            DivertIfLifeHigherPct: Get(Stat.DamageRemovedFromYourNearestPermanentMercenaryBeforeLifeOrEsPctIfTheirCurrentLifeIsHigherThanYours),
            NoDeathOnLinkedMercenaryDeath: Get(Stat.ObjectsLinkedToYourPermanenetMercenariesDoNotDieWhenTheyDie) != 0,
            InfiniteLinkDuration: Get(Stat.LinkSkillHaveInfiniteAttachmentDuration) != 0,
            LinkCostMorePct: Get(Stat.LinkSkillCostPlusPctFinal),
            GoldenGlory: Get(Stat.LightRadiusAdditiveModifiersApplyToBuffEffectOfLinkSkillsIfLinkTargetIsYourPermanentMercenary) != 0,
            CanUseUniqueRing: Get(Stat.MercenaryCanUseUniqueRing) != 0,
            CanUseUniqueAmulet: Get(Stat.MercenaryCanUseUniqueAmulet) != 0,
            CanUseUniqueBelt: Get(Stat.MercenaryCanUseUniqueBelt) != 0,
            CanUseUniqueHelmet: Get(Stat.MercenaryCanUseUniqueHelmet) != 0,
            CanUseUniqueBoots: Get(Stat.MercenaryCanUseUniqueBoots) != 0,
            CanUseUniqueGloves: Get(Stat.MercenaryCanUseUniqueGloves) != 0,
            CanUseUniqueWeaponsShieldsAndQuivers: Get(Stat.MercenaryCanUseUniqueWeaponsShieldsAndQuivers) != 0);
    }

    /// <summary>Builds the mercenary-entity mirror stats to publish on a spawned mercenary's <c>Stats</c> component
    /// (both for client <c>CanMercenaryEquipItem</c> checks outside town/hideout and for live entity stat inspection).
    /// Returns an empty list for temporary mercenaries.</summary>
    public static List<(uint Key, int Value)> LuminaryCompanionStats(Player player, int equippedUniqueCount, bool isPermanent) =>
        LuminaryCompanionStats(player, 83, equippedUniqueCount, isPermanent);

    public static List<(uint Key, int Value)> LuminaryCompanionStats(Player player, int mercenaryLevel, int equippedUniqueCount, bool isPermanent)
    {
        if (!isPermanent) return [];
        var b = LuminaryBonusesOf(player);
        var list = new List<(uint Key, int Value)>
        {
            (Stat.IsPermanentMercenary, 1),
        };
        void AddIf(uint key, int value) { if (value != 0) list.Add((key, value)); }
        int penalty = b.MercenaryDamagePenalty(mercenaryLevel);
        AddIf(Stat.DamagePlusPctFinalFromLuminary, penalty);
        AddIf(Stat.MinionDamagePlusPctFinalFromLuminary, penalty);
        AddIf(Stat.DamagePlusPctAndMinionDamagePlusPct, b.DamageIncreasedPct);
        AddIf(Stat.MaximumLifePlusPctAndMinionMaximumLifePlusPct, b.MaxLifeIncreasedPct);
        int perUniqueTotal = ActorScale.Saturate((long)b.DamageMorePerUniquePct * Math.Max(0, equippedUniqueCount));
        AddIf(Stat.DamagePlusPctFinalPerEquippedUnique, perUniqueTotal);
        AddIf(Stat.MinionDamagePlusPctFinalPerEquippedUnique, perUniqueTotal);
        AddIf(Stat.DamageTakenRecoupedAsLifePctIfLifeLowerThanParentsLife, b.RecoupIfLifeLowerPct);
        AddIf(Stat.ObjectsLinkedToYouDoNotDieWhenYouDie, b.NoDeathOnLinkedMercenaryDeath ? 1 : 0);
        AddIf(Stat.MercenaryCanUseUniqueRing, b.CanUseUniqueRing ? 1 : 0);
        AddIf(Stat.MercenaryCanUseUniqueAmulet, b.CanUseUniqueAmulet ? 1 : 0);
        AddIf(Stat.MercenaryCanUseUniqueBelt, b.CanUseUniqueBelt ? 1 : 0);
        AddIf(Stat.MercenaryCanUseUniqueHelmet, b.CanUseUniqueHelmet ? 1 : 0);
        AddIf(Stat.MercenaryCanUseUniqueBoots, b.CanUseUniqueBoots ? 1 : 0);
        AddIf(Stat.MercenaryCanUseUniqueGloves, b.CanUseUniqueGloves ? 1 : 0);
        AddIf(Stat.MercenaryCanUseUniqueWeaponsShieldsAndQuivers, b.CanUseUniqueWeaponsShieldsAndQuivers ? 1 : 0);
        return list;
    }

    /// <summary>Scales a mercenary's non-curse aura stat values and pool bonus by <paramref name="nonCurseAuraEffectPct"/>
    /// (e.g. +50% from Bestowed Knighthood), preserving boolean immunity flags and matching <see cref="AuraCatalog"/> rounding.</summary>
    public static PlayerMinions.Aura ScaleCompanionNonCurseAura(PlayerMinions.Aura aura, int nonCurseAuraEffectPct)
    {
        if (nonCurseAuraEffectPct == 0) return aura;
        var scaled = aura.Stats
            .Select(s => (s.Key, AuraCatalog.ScaleAuraStat(aura.EffectId, s.Key, s.Value, nonCurseAuraEffectPct)))
            .ToArray();
        var scaledPool = aura.PoolBonus is { } pool
            ? AuraCatalog.ScaleAuraPoolBonus(aura.EffectId, pool, nonCurseAuraEffectPct)
            : null;
        return aura with
        {
            Stats = scaled,
            PoolBonus = scaledPool,
            BuffValues = aura.BuffValues is null ? null : [.. scaled.Select(s => unchecked((uint)s.Item2))],
        };
    }

    // ---- Active companion helpers ----

    public static bool CompanionAliveInArea(Player player, ActiveCompanion? companion) =>
        companion is not null
        && player.Area.Monsters.TryGetValue(companion.EntityId, out var held)
        && ReferenceEquals(held, companion.Monster)
        && !held.Dead && held.Life > 0;

    internal static bool IsActivePermanentCompanion(Player player, uint entityId) =>
        player.Companion is { IsPermanent: true } comp
        && comp.EntityId == entityId
        && CompanionAliveInArea(player, comp);

    /// <summary>Applies Loyal Bodyguard damage diversion (before Ward, ES, Mana and Life) from the player to their
    /// nearest living permanent mercenary when the mercenary's current Life is strictly higher than the player's current Life.</summary>
    internal static int CompanionTakeOwnerHitLocked(Player player, int damage, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (damage <= 0 || player.Companion is not { IsPermanent: true } comp || !CompanionAliveInArea(player, comp))
            return 0;
        if (comp.Monster.Invulnerable || comp.Monster.Effects[Stat.BaseCannotBeDamaged] != 0)
            return 0;
        int pct = Math.Clamp(stats.GetValueOrDefault(
            Stat.DamageRemovedFromYourNearestPermanentMercenaryBeforeLifeOrEsPctIfTheirCurrentLifeIsHigherThanYours), 0, 100);
        if (pct <= 0) return 0;
        if (comp.Monster.Life <= player.PlayerLife) return 0;
        int share = (int)((long)damage * pct / 100);
        if (share <= 0) return 0;
        if (comp.DivertDamageToLifeLocked is { } apply)
            return Math.Clamp(apply(player, share, now), 0, share);
        // Fallback when no module damage handler is attached (e.g. unit tests): directly subtract from companion Life.
        int loss = (int)Math.Min(share, (long)comp.Monster.Life);
        if (loss <= 0) return 0;
        comp.Monster.Life -= (uint)loss;
        if (comp.Monster.Life == 0) comp.Monster.Dead = true;
        player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, comp.Monster.Life);
        return loss;
    }

    /// <summary>Loyal Bodyguard recoup half: if a permanent mercenary's current Life is strictly lower than the player's
    /// current Life when it takes hit damage, adds 40% (HM 30%) of the damage taken to its <paramref name="recoup"/>
    /// recovery over 4 seconds (scaled by the mercenary's life recovery rate).</summary>
    public static double CompanionRecoupHitLocked(Player player, SpawnedMonster companion, bool isPermanent,
        int damageTaken, RecoupRecovery recoup, double now)
    {
        if (!isPermanent || damageTaken <= 0 || companion.Dead || companion.Life == 0
            || companion.Effects[Stat.CannotRecoverLife] != 0)
            return 0;
        int pct = PlayerStatValues(player).GetValueOrDefault(
            Stat.PermanenetMercenaryDamageTakenRecoupedAsLifePctIfLifeLowerThanParentsLife);
        if (pct <= 0 || companion.Life >= player.PlayerLife) return 0;
        double rate = Math.Max(0, 1 + companion.Effects[Stat.LifeRecoveryRatePlusPct] / 100.0);
        double amount = damageTaken * (pct / 100.0) * rate;
        if (amount <= 0) return 0;
        recoup.Add(now, amount, 4.0);
        return amount;
    }

    // ---- Companion Taunt on Hit (Bestowed Knighthood) ----

    sealed record CompanionTauntEntry(Player Owner, ActiveCompanion Companion, double Until);
    static readonly RuleTable<SpawnedMonster, CompanionTauntEntry> CompanionTauntSources = new();

    /// <summary>Rolls and applies Taunt on hit from an active companion onto a hostile monster (including Bestowed
    /// Knighthood's 100% chance on permanent mercenaries).</summary>
    public static bool TryApplyCompanionTauntLocked(Player player, ActiveCompanion companion, SpawnedMonster target,
        double now, int extraChancePct = 0)
    {
        if (!CompanionAliveInArea(player, companion) || target.Dead || target.Life == 0 || !target.Hostile
            || target.Effects[Stat.CannotBeTaunted] != 0)
            return false;
        long chance = (companion.IsPermanent
                ? PlayerStatValues(player).GetValueOrDefault(Stat.PermanenetMercenaryChanceToTauntOnHitPct) : 0)
            + companion.Monster.Effects[Stat.ChanceToTauntOnHitPct]
            + extraChancePct;
        if (chance <= 0 || !RandomRolls.Chance((int)Math.Min(100, chance), 100, AreaRng(player)))
            return false;
        double seconds = FlaskGrounds.TauntSeconds / target.RecipientDebuffRate;
        double until = now + seconds;
        CompanionTauntSources.AddOrUpdate(target, new(player, companion, until));
        player.Area.Buffs.Set(target.ObjectId, new(FlaskGrounds.TauntedBuffRow, companion.EntityId,
            Values: TauntedBuffValues(companion.EntityId), U68: Buff.Seconds(seconds * target.RecipientDebuffRate)));
        target.PresentationChanged?.Invoke();
        return true;
    }

    internal static ActiveCompanion? ActiveCompanionTaunter(Player player, SpawnedMonster enemy, double now)
    {
        if (!CompanionTauntSources.TryGetValue(enemy, out var entry)) return null;
        if (entry.Until <= now || !CompanionAliveInArea(entry.Owner, entry.Companion)
            || !ReferenceEquals(entry.Owner.Area, player.Area))
        {
            if (entry.Until <= now || entry.Companion.Monster.Dead)
                player.Area.Buffs.Clear(enemy.ObjectId, FlaskGrounds.TauntedBuffRow, entry.Companion.EntityId);
            CompanionTauntSources.Remove(enemy);
            return null;
        }
        return entry.Companion;
    }

    internal static bool IsTauntedByPlayerCompanion(Player player, SpawnedMonster enemy, double now) =>
        player.Companion is { } comp && ReferenceEquals(ActiveCompanionTaunter(player, enemy, now), comp);

    /// <summary>Clears any active taunt buffs owned by a despawned or killed companion.</summary>
    public static void ClearCompanionTauntsLocked(Player player, uint companionId)
    {
        foreach (var (id, monster) in player.Area.Monsters)
        {
            if (!CompanionTauntSources.TryGetValue(monster, out var entry) || entry.Companion.EntityId != companionId)
                continue;
            CompanionTauntSources.Remove(monster);
            player.Area.Buffs.Clear(id, FlaskGrounds.TauntedBuffRow, companionId);
            monster.PresentationChanged?.Invoke();
        }
    }

    /// <summary>PoE Taunt penalty: a hostile monster taunted by an active companion deals 10% less damage to targets
    /// other than that companion (the player and minions).</summary>
    internal static double CompanionTauntedHitAgainstOtherFactor(Player player, SpawnedMonster attacker, double now) =>
        ActiveCompanionTaunter(player, attacker, now) is not null ? 0.9 : 1.0;

    // ---- Hostile Enemy Targeting & Hits on Active Companion ----

    sealed class CompanionIncomingHit(uint enemy, SpawnedMonster monster, AllyTarget target, MonsterAttack attack, int generation)
    {
        public readonly uint Enemy = enemy;
        public readonly SpawnedMonster Monster = monster;
        public readonly AllyTarget Target = target;
        public readonly MonsterAttack Attack = attack;
        public readonly int Generation = generation;
        public bool Started;
        public double ContactAt;
        public ushort Sequence = MonsterActionSequence;
    }

    static readonly RuleTable<Player, List<CompanionIncomingHit>> CompanionIncomingHits = new();

    static List<CompanionIncomingHit> CompanionIncomingList(Player player) =>
        CompanionIncomingHits.GetOrCreateValue(player);

    internal static bool HasCompanionIncomingHit(Player player, uint enemyId, int generation)
    {
        if (CompanionIncomingHits.TryGetValue(player, out var list))
            foreach (var hit in list)
                if (hit.Enemy == enemyId && hit.Generation == generation) return true;
        return false;
    }

    internal static bool CompanionEnemyOrderLocked(Player player, uint id, SpawnedMonster enemy, (int X, int Y) here,
        double now, double bestOtherDistance, bool otherTaunted)
    {
        var current = player.Companion;
        if (enemy.Attack is not { } attack || current is null && ObservedAllies(player).IsEmpty) return false;
        bool taunted = false;
        double distance = bestOtherDistance;
        AllyTarget? target = null;
        if (current != null && CompanionAliveInArea(player, current)
            && !current.Monster.Invulnerable && current.Monster.Effects[Stat.BaseCannotBeDamaged] == 0)
        {
            double d = Dist(here, current.Monster.Walk.Position(now));
            bool forced = IsTauntedByPlayerCompanion(player, enemy, now);
            if (d <= enemy.AggroRange && (forced || !otherTaunted && d < distance)
                && EnemyCanReachAlly(player, id, enemy, current.Monster, d, now))
            {
                taunted = forced;
                distance = d;
                target = new(current.EntityId, current.Monster, current, null);
            }
        }
        if (!taunted && !otherTaunted
            && ClosestObservedAlly(player, id, enemy, here, now, ref distance) is { } observed)
            target = observed;
        if (target is not { } comp) return false;
        if (!TryChooseAllyAttackLocked(player, id, enemy, comp.Monster, distance, now, lowLifeSuicide: false,
            out attack))
            return false;
        var to = comp.Monster.Walk.Position(now);
        double reach = attack.Range + LivingCollision.Size(comp.Monster);
        if (distance > reach)
        {
            if (MonsterImmobile(enemy)) return false;
            double factor = distance > 0 ? Math.Max(1, attack.Range - 1) / distance : 0;
            var aim = ((int)Math.Round(to.X + (here.X - to.X) * factor), (int)Math.Round(to.Y + (here.Y - to.Y) * factor));
            if (enemy.LastTarget is { } old && (Dist(old, to) < 5 || Dist(old, aim) < 5) && now < enemy.Walk.ArrivesAt)
            {
                CommitAllyOrderLocked(player, enemy, here, now, attack);
                return true;
            }
            // Back off when a previous chase onto this target ended short/blocked instead of spamming moves at 30 Hz.
            if (now >= enemy.Walk.ArrivesAt && now < enemy.NextChaseRetryAt)
            {
                if (!taunted) return false;
                CommitAllyOrderLocked(player, enemy, here, now, attack);
                return true;
            }
            if (player.Connection.LockstepClient)
            {
                if (!LockstepTakesMove(here, aim)) aim = to;
                if (!LockstepTakesMove(here, aim))
                {
                    // Within 2 cells of the companion (too short for a lockstep Move): swing if close enough,
                    // otherwise back off cleanly rather than stalling forever.
                    if (distance <= reach + 2) goto SwingAtCompanion;
                    enemy.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
                    if (!taunted) return false;
                    CommitAllyOrderLocked(player, enemy, here, now, attack);
                    return true;
                }
                if (InAreaFrame(player))
                {
                    CommitAllyOrderLocked(player, enemy, here, now, attack);
                    int gen = ++enemy.ActionGeneration;
                    enemy.LastTarget = to;
                    enemy.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
                    player.Minions.OutputQueue.Add(new([], null, id, enemy, Action: gen, At: aim, WorldId: id));
                    return true;
                }
            }
            int generation = ++enemy.ActionGeneration;
            enemy.LastTarget = to;
            enemy.Walk.Order(aim.Item1, aim.Item2, now);
            if (enemy.Walk.Destination == here)
            {
                enemy.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
                if (!taunted) return false;
                CommitAllyOrderLocked(player, enemy, here, now, attack);
                return true;
            }
            CommitAllyOrderLocked(player, enemy, here, now, attack);
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStarted(id, here.X, here.Y, aim.Item1, aim.Item2,
                0x2909, NextMonsterMoveSequence(player, enemy), player.MonsterOrderFlags), null, id, enemy, Action: generation, WorldId: id));
            return true;
        }
    SwingAtCompanion:
        if (enemy.Kit.Count > 0 && !BossKits.Ready(enemy, attack, AllyOrderReadyAt(player, now)))
        {
            if (!taunted) return false;
            CommitAllyOrderLocked(player, enemy, here, now, attack);
            return true;
        }
        CommitAllyOrderLocked(player, enemy, here, now, attack);
        int action = ++enemy.ActionGeneration;
        enemy.LastTarget = null;
        var incoming = new CompanionIncomingHit(id, enemy, comp, attack, action);
        CompanionIncomingList(player).Add(incoming);
        // A transient NPC can disappear with the ordering connection before the
        // client sees the swing. Its hold is the attack's own time, not the hit's.
        if (comp.Companion is null) enemy.BusyUntil = now + MonsterBuffedSkillSeconds(enemy, attack, attack.Seconds);
        else HoldForCompanionSwing(player, incoming);
        player.Minions.OutputQueue.Add(new([], null, id, enemy, PlayerMinions.OutputKind.GolemIncoming, Action: action));
        return true;
    }

    static void HoldForCompanionSwing(Player player, CompanionIncomingHit hit)
    {
        var area = player.Area;
        SetUnshownSwing(hit.Monster, () => !hit.Started
            && UnshownSwingStands(player, area, hit.Enemy, hit.Monster, hit.Generation)
            && CompanionIncomingList(player).Contains(hit) && hit.Target.Current(player));
    }

    internal static byte[]? CompanionIncomingPresentation(Player player, PlayerMinions.Output output)
    {
        if (!CompanionIncomingHits.TryGetValue(player, out var list)) return null;
        var hit = list.FirstOrDefault(h => h.Enemy == output.TargetId && h.Generation == output.Action);
        if (hit is null || hit.Started || hit.Monster.Dead || hit.Monster.ActionGeneration != hit.Generation
            || !hit.Target.Current(player))
            return null;
        double now = LockstepOrderStart(player, AreaTime(player));
        if (!MonsterSummonMayAct(player, hit.Monster, now)) return null;
        if (hit.Monster.Kit.Count > 0 && !BossKits.Ready(hit.Monster, hit.Attack, now))
        {
            // Only a swing at a transient NPC wrote a deadline; a companion's swing wrote none to give up.
            if (hit.Target.Companion is null && double.IsFinite(hit.Monster.BusyUntil)) hit.Monster.BusyUntil = now;
            hit.Monster.ActionGeneration++;
            return null;
        }
        var from = hit.Monster.Walk.Position(now);
        var to = hit.Target.Monster.Walk.Position(now);
        hit.Started = true;
        hit.Sequence = hit.Monster.NextSequence();
        double seconds = MonsterBuffedSkillSeconds(hit.Monster, hit.Attack, hit.Attack.Seconds);
        hit.ContactAt = now + seconds * (hit.Attack.Release?.Fraction ?? 0.5);
        hit.Monster.BusyUntil = now + seconds;
        hit.Monster.Walk.Order(from.X, from.Y, now);
        if (hit.Monster.Kit.Count > 0) BossKits.Consume(hit.Monster, hit.Attack, now);
        return InstanceProtocol.ActionStartedNow(hit.Enemy, from.X, from.Y, to.X, to.Y, hit.Attack.SkillId,
            hit.Sequence, player.MonsterOrderFlags, hit.Target.EntityId);
    }

    internal static void CompanionIncomingContactsLocked(Player player, double now)
    {
        if (!CompanionIncomingHits.TryGetValue(player, out var list) || list.Count == 0) return;
        for (int i = 0; i < list.Count;)
        {
            var hit = list[i];
            if (player.Area.Monsters.GetValueOrDefault(hit.Enemy) != hit.Monster || hit.Monster.Dead
                || hit.Monster.ActionGeneration != hit.Generation || !hit.Target.Current(player)
                || hit.Target.Observer != null && !hit.Monster.Hostile
                || !MonsterSummonMayAct(player, hit.Monster, now))
            {
                list.RemoveAt(i);
                // A swing at a transient NPC dropped before it was shown gives up its deadline; a scripted hold stays.
                if (hit.Target.Companion is null && !hit.Started && hit.Monster.ActionGeneration == hit.Generation
                    && double.IsFinite(hit.Monster.BusyUntil))
                    hit.Monster.BusyUntil = now;
                continue;
            }
            if (!hit.Started || now < hit.ContactAt) { i++; continue; }
            list.RemoveAt(i);
            if (MonsterActionFactor(hit.Monster, now) == 0) continue;
            var attack = MonsterAttackForAllyHit(player, hit.Monster, hit.Attack, hit.Sequence, now);
            if (attack.Projectile is { } projectile)
            {
                ShootAtAlly(player, hit, attack, projectile, now);
                continue;
            }
            if (Dist(hit.Monster.Walk.Position(now), hit.Target.Monster.Walk.Position(now))
                > attack.Range + LivingCollision.Size(hit.Target.Monster) + 2)
                continue;
            if (ReleaseStormOrbAtAlly(player, hit.Enemy, hit.Monster, hit.Target.Monster, attack,
                hit.Target.Monster.Walk.Position(now), now)) continue;
            var splash = MonsterSplashStrike(player, hit.Enemy, hit.Monster, attack,
                hit.Target.Monster.Walk.Position(now),
                hit.Target.EntityId, hit.Sequence);
            if (hit.Target.Companion is { } companion)
            {
                bool landed = CompanionTakeEnemyHitLocked(player, companion, hit.Enemy, hit.Monster, attack, now,
                    sequence: hit.Sequence, onBlocked: splash is null ? null : splash.MarkBlocked);
                if (attack.Effect == MercenaryFireLightningStrike)
                    ReleaseMercenaryFireLightningStrike(player, hit.Enemy, hit.Monster, attack, companion.EntityId, hit.Target.Monster.Walk.Position(now), now, hit.Sequence, landed);
                if (landed) GainStaticEnergy(player, hit.Enemy, hit.Monster, attack);
                if (landed && splash is { Blocked: false }) QueueMonsterMeleeSplash(player, splash);
            }
            else if (MonsterAttackCanReach(hit.Target.Monster, attack) && hit.Target.Observer!.TryGetTarget(out var ally))
            {
                ally.Hit(hit.Enemy, now);
                GainStaticEnergy(player, hit.Enemy, hit.Monster, attack);
                QueueMonsterMeleeSplash(player, splash);
            }
        }
    }

    static void ShootAtAlly(Player player, CompanionIncomingHit hit, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo projectile, double now)
    {
        var session = ProjectilesFor(player);
        (int X, int Y)? aim = hit.Target.Companion == null ? hit.Target.Monster.Walk.Position(now) : null;
        session.Schedule(session.Runtime.Now, () => CurrentGameWork && !player.Closed && !player.LeavingArea,
            () => MonsterProjectileUse(session, hit.Enemy, hit.Monster, attack, projectile, hit.Generation,
                hit.Target.EntityId, orderedAim: aim, sequence: hit.Sequence));
    }

    static readonly RuleTable<ActiveCompanion, Queue<(double At, int Fire)>> CompanionFireHits = new();

    public static (double Life, double EnergyShield) CompanionRegenerationPerMinute(
        SpawnedMonster body, uint maxShield, double now, int groundRegen = 0)
    {
        var effects = body.Effects;
        long flat = effects[Stat.BaseLifeRegenerationRatePerMinute]
            + (long)body.Level * effects[Stat.LifeRegenerationRatePerMinutePerLevel];
        long percent = (long)groundRegen + effects[Stat.LifeRegenerationRatePerMinutePct]
            + (long)(maxShield / 500) * effects[Stat.LifeRegenerationRatePerMinutePctPer500MaximumEnergyShield];
        if (effects[Stat.LifeRegenerationPerMinutePctPerAilmentAffectingYou] is int perKind and not 0)
        {
            int kinds = System.Numerics.BitOperations.PopCount((uint)ElementalHitAilmentsOn(body, now));
            if (body.Bleeds.BurningAt(now)) kinds++;
            if (body.Poisons.Stacks(now) > 0) kinds++;
            percent += (long)kinds * perKind;
        }
        if (maxShield >= 500) flat += effects[Stat.LifeRegenerationPerMinuteIfYouHaveAtLeast500MaximumEnergyShield];
        if (maxShield >= 1000) flat += effects[Stat.LifeRegenerationPerMinuteIfYouHaveAtLeast1000MaximumEnergyShield];
        if (maxShield >= 1500) flat += effects[Stat.LifeRegenerationPerMinuteIfYouHaveAtLeast1500MaximumEnergyShield];
        if (MonsterOnLowLife(body))
        {
            flat += effects[Stat.LifeRegenerationRatePerMinuteWhileOnLowLife];
            percent += effects[Stat.LifeRegenerationRatePerMinutePctWhenOnLowLife];
        }
        if (body.Walk.Moving(now))
        {
            flat += effects[Stat.LifeRegenerationPerMinuteWhileMoving];
            percent += effects[Stat.LifeRegenerationRatePerMinutePctWhileMoving];
        }
        else percent += (long)effects[Stat.LifeRegenerationRatePerMinutePctWhileStationary]
            + effects[Stat.WhileStationaryGainLifeRegenerationRatePerMinutePct];
        if (flat == 0 && percent == 0 && effects[Stat.LifeRegenerationPerMinutePer1PctUncappedFireDamageResistance] == 0)
            return default;

        int Get(uint key) => key switch
        {
            Stat.BaseLifeRegenerationRatePerMinute => ActorScale.Saturate(flat),
            Stat.LifeRegenerationRatePerMinutePct => ActorScale.Saturate(percent),
            Stat.UncappedFireDamageResistancePct when effects[Stat.LifeRegenerationPerMinutePer1PctUncappedFireDamageResistance] != 0
                => CompanionHitResistance(body, DamageType.Fire, now).Value,
            _ => effects[key],
        };
        return PanelStats.LifeRegeneration(Get, body.MaxLife, maxShield);
    }

    public static int CompanionRecoveryCeilingPct(SpawnedMonster body) => MonsterRecoveryCeilingPct(body);

    static long CompanionGlobalDefences(MonsterModEffects effects) =>
        (long)effects[Stat.GlobalDefencesPlusPct] + effects[Stat.CombinedGlobalDefencesPlusPct]
        + effects[Stat.CombinedArmourAndEvasionRatingPlusPct] + effects[Stat.EvasionAndPhysicalDamageReductionRatingPlusPct];

    public static double CompanionArmour(MonsterModEffects effects, bool emptyShield) =>
        CompanionArmour(effects, emptyShield, 0, 0);

    static double CompanionArmour(MonsterModEffects effects, bool emptyShield, long flat, long increased)
    {
        if (effects[Stat.YouHaveNoArmourOrEnergyShield] != 0 || effects[Stat.NoPhysicalDamageReductionRating] != 0)
            return 0;
        flat += effects[Stat.BasePhysicalDamageReductionRating];
        increased += CompanionGlobalDefences(effects) + effects[Stat.PhysicalDamageReductionRatingPlusPct]
            + (emptyShield ? effects[Stat.ArmourPlusPctWhileNoEnergyShield] : 0);
        return Math.Max(0, flat) * Math.Max(0, 1 + increased / 100d)
            * Math.Max(0, 1 + effects[Stat.DeterminationAuraArmourPlusPctFinal] / 100d)
            * Math.Max(0, 1 + effects[Stat.BasaltFlaskArmourPlusPctFinal] / 100d)
            * Math.Max(0, 1 + effects[Stat.ArmourPlusPctFinalFromSeismicCryBuff] / 100d);
    }

    static double CompanionArmourAt(ActiveCompanion companion, double now, bool projectile = false)
    {
        var body = companion.Monster;
        var effects = body.Effects;
        bool moving = body.Walk.Moving(now);
        long flat = moving ? 0 : effects[Stat.ArmourWhileStationary];
        long increased = moving ? 0 : effects[Stat.ArmourPlusPctWhileStationary];
        if (projectile) increased += effects[Stat.PhysicalDamageReductionRatingPlusPctAgainstProjectiles];
        if (now - companion.AttackBlockedAt is >= 0 and <= RecentEvents.WindowSeconds
            || now - companion.SpellBlockedAt is >= 0 and <= RecentEvents.WindowSeconds)
            flat += effects[Stat.XArmourIfYouHaveBlockedRecently];
        if (effects[Stat.ArmourIncreasedByOvercappedFireResistance] != 0)
        {
            var fire = CompanionHitResistance(body, DamageType.Fire, now);
            increased += DamageModel.Overcap(fire.Value, fire.Maximum);
        }
        return CompanionArmour(effects, companion.CurrentEnergyShield?.Invoke() == 0, flat, increased);
    }

    static double CompanionHitArmour(ActiveCompanion companion, double rating, bool ranged, double now, Random random)
    {
        CompanionDefences.TryGetValue(companion, out var defence);
        return AllyHitArmour(companion.Monster.Effects, rating, ranged, true,
            defence?.Recovery.Recent.Happened(StatConditions.SuppressedSpell, now) == true,
            defence?.Shield.Maximum ?? 0, defence?.Shield.Current ?? 0, random);
    }

    static int CompanionEvasionAt(ActiveCompanion companion, double now)
    {
        var body = companion.Monster;
        var effects = body.Effects;
        bool full = body.MaxLife > 0 && body.Life >= body.MaxLife;
        bool moving = body.Walk.Moving(now);
        long increased = CompanionGlobalDefences(effects);
        if (full) increased += effects[Stat.EvasionRatingPlusPctWhenOnFullLife];
        if (MonsterOnLowLife(body)) increased += effects[Stat.EvasionRatingPlusPctWhenOnLowLife];
        increased += moving ? effects[Stat.EvasionRatingPlusPctWhileMoving] : effects[Stat.EvasionRatingPlusPctWhileStationary];
        if (effects[Stat.CurrentlyHasOnslaught] != 0 || now < companion.WarcryOnslaughtUntil)
            increased += effects[Stat.EvasionRatingPlusPctWhileOnslaughtIsActive];
        if (effects[Stat.EvasionRatingIncreasedByOvercappedColdResistance] != 0)
        {
            var cold = CompanionHitResistance(body, DamageType.Cold, now);
            increased += DamageModel.Overcap(cold.Value, cold.Maximum);
        }
        int basis = ActorScale.Saturate((long)(Monsters.BaseEvasion(body.Level) ?? 0)
            + (full ? effects[Stat.EvasionRatingPlusWhenOnFullLife] : 0));
        return effects.Evasion(basis, ActorScale.Saturate(increased));
    }

    public static DamageModel.ResistanceValue CompanionHitResistance(SpawnedMonster m, DamageType type, double now) =>
        MonsterHitResistance(m, type, default, now);

    /// <summary>Mitigates a self-inflicted fire hit (such as Enmity's Embrace's <c>self_fire_damage_on_skill_use</c>)
    /// through the companion's fire resistance, elemental reduction, damage taken, Fortification, Soul Link, item recoup,
    /// Ward, and Guard-like hit modifiers. Returns the remaining fire damage to apply to Guard, Energy Shield, and Life.</summary>
    public static int CompanionResolveSelfFireHitLocked(Player player, ActiveCompanion comp, int rawFire, double now, out bool healed)
    {
        healed = false;
        var m = comp.Monster;
        if (rawFire <= 0 || !CompanionAliveInArea(player, comp) || m.Invulnerable || InGracePeriod(player)) return 0;
        var effects = m.Effects;
        if (effects[Stat.BaseCannotBeDamaged] != 0 || effects.IsImmuneTo(DamageType.Fire)
            || BastionProtectionStat(player.Area, m, BastionInvulnerabilityBuffRow, now) != 0)
            return 0;

        int Get(uint key) => effects[key];
        var resistance = CompanionHitResistance(m, DamageType.Fire, now);
        int value = (int)Math.Clamp(Math.Round(
            DamageModel.Mitigate(DamagePacket.Of(DamageType.Fire, rawFire, rawFire), _ => resistance)[DamageType.Fire].Min),
            0, int.MaxValue);
        int elementalReduction = CompanionElementalReduction(m, now);
        bool blockedRecently = now - comp.AttackBlockedAt is >= 0 and <= RecentEvents.WindowSeconds
            || now - comp.SpellBlockedAt is >= 0 and <= RecentEvents.WindowSeconds;
        int share = MinionArmourShare(effects, DamageType.Fire, blockedRecently)
            + BastionProtectionStat(player.Area, m, BastionPrismplateBuffRow, now);
        double hitArmour = share > 0 && value > 0
            ? CompanionHitArmour(comp, CompanionArmourAt(comp, now), ranged: false, now, AreaRng(player)) : 0;
        value = PlayerHitMitigation.AfterResistance(DamageType.Fire, value, 0, elementalReduction,
            (int)Math.Min(int.MaxValue, hitArmour), share, Get(Stat.KeystoneSacredBastion) != 0, 0);
        value = (int)Math.Clamp(value + PlayerDamageTaken.Flat(DamageType.Fire, attack: false, Get), 0, int.MaxValue);

        double increased = (effects[Stat.UnaffectedByShock] == 0
                ? m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) : 0)
            + m.Ailments.ChillDamageTakenPct(now) + m.Ailments.FrozenDamageTakenPct(now)
            + Get(Stat.DamageTakenPlusPctFromHits)
            + (MonsterOnFullLife(m) ? Get(Stat.DamageTakenPlusPctOnFullLife) : 0)
            + (comp.EnergyShieldFull?.Invoke() == true ? Get(Stat.DamageTakenPlusPctWhileEsFull) : 0)
            + (MonsterOnLowLife(m) ? Get(Stat.DamageTakenPlusPctOnLowLife) : 0)
            + AllyHitDebuffIncrease(m, DamageType.Fire, now)
            + PlayerDamageTaken.IncreasedPct(DamageType.Fire, melee: false, Get, spell: false, projectile: false);
        var linkDef = CompanionLinkDefenceAt(player, comp, CharacterPlayerStats(player), now);
        double fortificationFactor = CompanionFortificationHitFactorLocked(player, m, now);
        value = (int)Math.Clamp(Math.Round(value * linkDef.DamageTakenFactor * Math.Max(0, 1 + increased / 100d)
            * fortificationFactor * AllyFinalHitFactor(m, DamageType.Fire, now)), 0, int.MaxValue);
        if (value <= 0) return 0;

        if (effects[Stat.BaseElementalDamageHeals] != 0)
        {
            uint lifeCeiling = MonsterRecoveryCeiling(m, m.Life, m.MaxLife);
            if (m.Life < lifeCeiling && RecoverMinionElementalDamageAsLife(m, Math.Min(value, lifeCeiling - m.Life)))
            {
                healed = true;
                player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
            }
            return 0;
        }
        if (CompanionDefences.TryGetValue(comp, out var connected))
            connected.Recovery.Recoup(m, connected.Shield, DamagePacket.Of(DamageType.Fire, value, value),
                now, suppressed: false, critical: false, enemy: false);
        value = comp.Ward.Damage(value, now, Get);
        if (value > 0 && comp.ModifyTakenHitLocked is { } modify)
            value = Math.Clamp(modify(value, now), 0, value);
        if (value > 0 && linkDef.SoulLinkEsInterceptPct > 0 && player.EnergyShield.Current > 0)
        {
            int intercept = (int)((long)value * linkDef.SoulLinkEsInterceptPct / 100);
            uint esBefore = player.EnergyShield.Current;
            int remaining = player.EnergyShield.Damage(intercept, bypass: false, now);
            value -= intercept - remaining;
            if (player.EnergyShield.Current != esBefore)
                player.Frames.Area?.Life.ChangedEnergyShield(player, InstanceProtocol.LifeReasonHit);
        }
        return Math.Max(0, value);
    }

    static int CompanionElementalReduction(SpawnedMonster m, double now)
    {
        int elementalReduction = m.Effects[Stat.AdditionalElementalDamageReductionPct];
        if (m.Effects[Stat.AdditionalElementalDamageReductionAsHalfOfChaosResistance] != 0)
        {
            var chaos = CompanionHitResistance(m, DamageType.Chaos, now);
            elementalReduction += Math.Max(0, DamageModel.Capped(chaos.Value, chaos.Maximum)) / 2;
        }
        return elementalReduction;
    }

    /// <summary>Applies an enemy melee, area, or projectile hit to the player's active companion, delegating final
    /// mitigation/recoup/death to <see cref="ActiveCompanion.ApplyDamageLocked"/> when provided.</summary>
    internal static bool CompanionTakeEnemyHitLocked(Player player, ActiveCompanion comp, uint attacker,
        SpawnedMonster source, MonsterAttack attack, double now, bool area = false, bool actorSource = true,
        bool projectileContact = false, ushort sequence = MonsterActionSequence) =>
        CompanionTakeEnemyHitLocked(player, comp, attacker, source, attack, now, area, actorSource, projectileContact,
            sequence, out _, null);

    // A caller that needs to know a blocked hit takes the callback as a required parameter.
    internal static bool CompanionTakeEnemyHitLocked(Player player, ActiveCompanion comp, uint attacker,
        SpawnedMonster source, MonsterAttack attack, double now, Action? onBlocked, bool area = false,
        bool actorSource = true, bool projectileContact = false, ushort sequence = MonsterActionSequence) =>
        CompanionTakeEnemyHitLocked(player, comp, attacker, source, attack, now, area, actorSource, projectileContact,
            sequence, out _, onBlocked);

    // hitRolled: the companion passed every refusal that comes before its avoidance and hit rolls.
    static bool CompanionTakeEnemyHitLocked(Player player, ActiveCompanion comp, uint attacker,
        SpawnedMonster source, MonsterAttack attack, double now, bool area, bool actorSource, bool projectileContact,
        ushort sequence, out bool hitRolled, Action? onBlocked = null)
    {
        hitRolled = false;
        if (!CompanionAliveInArea(player, comp) || comp.Monster.Invulnerable
            || !projectileContact && !MonsterAttackCanReach(comp.Monster, attack)
            || comp.Monster.Effects[Stat.BaseCannotBeDamaged] != 0
            || BastionProtectionStat(player.Area, comp.Monster, BastionInvulnerabilityBuffRow, now) != 0
            || FriendlyCastShieldBlocksLocked(player, source, comp.Monster.Walk.Position(now), now))
            return false;
        var m = comp.Monster;
        if (MercenaryChainHookContact(player, attacker, source, attack, m.Walk.Position(now), now)) return false;
        hitRolled = true;
        var random = player.IncomingHitRandom;
        double armourAtImpact = CompanionArmourAt(comp, now, projectileContact);
        bool fullShield = comp.EnergyShieldFull?.Invoke() == true;
        var effects = m.Effects;
        int Get(uint stat) => effects[stat];
        bool spellHit = attack.Spell && !attack.Secondary;
        bool acrobatics = Get(Stat.KeystoneAcrobatics) != 0;
        bool suppressedRecently = (Get(Stat.SpellSuppressionChancePctIfSuppressedSpellRecently) != 0
            || Get(Stat.SpellDamagePctSuppressedIfNotSuppressedSpellRecently) != 0)
            && CompanionDefences.TryGetValue(comp, out var events)
            && events.Recovery.Recent.Happened(StatConditions.SuppressedSpell, now);
        int suppression = ActorScale.Saturate(MinionSuppressionChance(effects, suppressedRecently));
        if (projectileContact && MonsterAvoidsProjectile(m, random)) return false;
        int spellDodge = (int)Math.Clamp((long)Get(Stat.ChanceToDodgeSpellsPct)
            + (acrobatics ? Math.Max(0, suppression) / 2 : 0), 0, DamageModel.SpellDodgeChanceCap);
        if (spellHit && !attack.CannotBeBlockedDodgedOrSuppressed && spellDodge > 0
            && RandomRolls.Chance(spellDodge, 100, random)) return false;
        int hitChance = 100;
        bool attackHit = !attack.Spell && !attack.Secondary;
        bool melee = attackHit && MonsterAttackIsMelee(attack) && !projectileContact;
        if (attackHit && effects[Stat.AttacksNeverHitYou] != 0) return false;
        if (attackHit && !attack.GuaranteedAccuracy && !MonsterAttackCannotBeEvaded(source.Effects, effects.Stats))
        {
            int evasion = CompanionEvasionAt(comp, now);
            if (GolemBlind.TryGetValue(m, out var blind)) evasion = blind.Apply(evasion, now, GolemBlindImmune(m));
            int accuracy = source.Effects.Accuracy(Monsters.BaseAccuracy(source.Variety, source.Level) ?? 0);
            accuracy = MonsterBlindRating(player, attacker, source, accuracy, now);
            hitChance = MonsterAdditionalEvasion(m, DamageModel.AccuracyHitChance(evasion, accuracy));
            if (random.Next(100) >= hitChance) return false;
        }
        var currentPlayer = PlayerStatValues(player);
        var linkDef = CompanionLinkDefenceAt(player, comp, currentPlayer, now);
        bool versatile = effects[Stat.KeystoneVersatileCombatant] != 0;
        bool glancing = effects[Stat.KeystoneGlancingBlows] != 0;
        int Cap(uint bonus) => (int)Math.Max(0, Math.Min(DamageModel.BlockChanceCap,
            (long)DamageModel.DefaultMaxBlockChance + effects[bonus]) - (versatile ? 10 : 0));
        int attackCap = Cap(Stat.MaximumBlockPct);
        long attackBlock = (long)effects[Stat.MonsterBaseBlockPct] + effects[Stat.AdditionalBlockPct]
            + effects[Stat.AttackBlockPct];
        long projectileBonus = ProjectileBlockBonus(projectileContact, false,
            effects[Stat.AdditionalBlockChanceAgainstProjectilesPct]);
        attackBlock += projectileBonus;
        if (effects[Stat.BlockChancePctVsCursedEnemies] != 0 && source.HasCurses && source.Curses.HasActive(now))
            attackBlock += effects[Stat.BlockChancePctVsCursedEnemies];
        if (effects[Stat.BlockChancePctVsTauntedEnemies] != 0 && TauntedForHit(player, source, now))
            attackBlock += effects[Stat.BlockChancePctVsTauntedEnemies];
        bool blockedSpellRecently = now - comp.SpellBlockedAt is >= 0 and <= RecentEvents.WindowSeconds;
        bool blockedAttackRecently = now - comp.AttackBlockedAt is >= 0 and <= RecentEvents.WindowSeconds;
        if (blockedSpellRecently)
            attackBlock += effects[Stat.AttackBlockPctIfBlockedASpellRecently];
        var fireHits = effects[Stat.AttackBlockPctPer200FireHitDamageTakenRecently] != 0
            ? CompanionFireHits.GetOrCreateValue(comp) : null;
        if (fireHits is not null)
        {
            while (fireHits.TryPeek(out var prior) && prior.At <= now - 4) fireHits.Dequeue();
            attackBlock += Math.Min(int.MaxValue, fireHits.Where(hit => hit.At <= now).Sum(hit => (long)hit.Fire) / 200)
                * effects[Stat.AttackBlockPctPer200FireHitDamageTakenRecently];
        }
        // The spell conversions read the attack block without the projectile bonus (PoB's BlockChance).
        long spellAttackBlock = Math.Max(0, ActorScale.Saturate(attackBlock - projectileBonus));
        attackBlock = Math.Max(0, ActorScale.Saturate(attackBlock));
        if (glancing) { attackBlock *= 2; spellAttackBlock *= 2; }
        long block = attackBlock;
        int maxBlock = attackCap;
        if (attack.Spell)
        {
            maxBlock = Cap(Stat.BaseMaximumSpellBlockPct);
            block = (long)effects[Stat.BaseSpellBlockPct] + effects[Stat.AdditionalSpellBlockPct] + (comp.ExtraSpellBlock?.Invoke() ?? 0);
            if (MonsterOnLowLife(m)) block += effects[Stat.SpellBlockPctWhileOnLowLife];
            if (blockedAttackRecently)
                block += effects[Stat.SpellBlockPctIfBlockedAnAttackRecently];
            // Flat gains from attack block join the spell base before the Glancing Blows doubling (as for the player).
            int perFive = effects[Stat.SpellBlockPctPer5AttackBlock];
            bool protective = linkDef.ProtectiveBlockChance is not null;
            long attackForSpell = effects[Stat.CannotBlockAttacks] != 0 ? 0 : protective
                ? Math.Clamp(linkDef.ProtectiveBlockChance!.Value, 0, linkDef.ProtectiveMaxBlockChance ?? attackCap)
                : Math.Min(spellAttackBlock, attackCap);
            long overcap = versatile && !protective && effects[Stat.CannotBlockAttacks] == 0
                ? Math.Max(0, spellAttackBlock - attackCap) : 0;
            block = CompanionSpellBlock(block, perFive, attackForSpell, overcap, glancing);
        }
        else if (linkDef.ProtectiveBlockChance is int protBlock && linkDef.ProtectiveMaxBlockChance is int protMax)
        {
            block = protBlock;
            maxBlock = protMax;
        }
        if (effects[Stat.NeverBlock] != 0 || effects[attack.Spell ? Stat.CannotBlockSpells : Stat.CannotBlockAttacks] != 0)
            block = 0;
        long blockLuck = (long)m.Effects[Stat.BaseBlockLuck]
            + m.Effects[attack.Spell ? Stat.SpellBlockLuck : Stat.AttackBlockLuck]
            + m.Effects[attack.Spell ? Stat.BaseSpellBlockLuck : Stat.BaseAttackBlockLuck]
            + ((blockedAttackRecently || blockedSpellRecently)
                && effects[Stat.SpellAndAttackBlockChanceIsLuckyIfBlockedRecently] != 0 ? 1 : 0);
        int chance = (int)Math.Clamp(block, 0, maxBlock);
        bool blocked = !attack.Secondary && !attack.CannotBeBlockedDodgedOrSuppressed
            && DamageModel.Blocks(chance, blockLuck == 0 ? random.Next(100) : random.NextDouble() * 100,
                blockLuck > 0, blockLuck < 0, stable: effects[Stat.LuckyOrUnluckyEffectsAreInsteadUnexciting] != 0);
        void RecordIncoming(bool tookDamage, bool suppressedSpell, long lifeDamage)
        {
            if (!CompanionDefences.TryGetValue(comp, out var binding)) return;
            var recent = binding.Recovery.Recent;
            recent.Record(StatConditions.BeenHit, now);
            if (blocked)
            {
                recent.Record(StatConditions.Blocked, now);
                recent.Record(spellHit ? StatConditions.BlockedSpell : StatConditions.BlockedAttack, now);
            }
            if (suppressedSpell) recent.Record(StatConditions.SuppressedSpell, now);
            if (!tookDamage) return;
            recent.Record(StatConditions.TakenDamage, now);
            if (spellHit) recent.Record(StatConditions.TakenSpellDamage, now);
            if (lifeDamage > 0 && lifeDamage * 100L >= 15L * m.MaxLife)
                recent.Record(StatConditions.TakenSavageHit, now);
        }
        void ChillAttackerWhenHit()
        {
            if (comp.IsPermanent && source is { Hostile: true, Dead: false, Life: > 0 }
                && m.Effects[Stat.ChillEnemyWhenHitDurationMs] is > 0 and var chillMs)
            {
                int SourceStat(uint key) => m.Effects[key];
                InflictedLocked(player, source, source.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill,
                    chillMs / 1000d, now, SourceStat, key => source.Effects[key],
                    AilmentArea(SourceStat, _ => 0, spell: false), stated: 30,
                    default(MonsterElementalAilments.ShockRules), attachment: null, ownAilment: false),
                    countAsInflicted: true, ownAilment: false);
            }
            if (comp.IsPermanent && MinionMayTarget(source)
                && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(attacker), source)
                && RandomRolls.Chance(m.Effects[Stat.ApplyCoveredInAshToAttackerWhenHitPct], 100, random))
            {
                CoverInAshLocked(source, now, now + HitDebuffSeconds / source.RecipientDebuffRate);
                source.PresentationChanged?.Invoke();
            }
        }
        if (blocked)
        {
            onBlocked?.Invoke();
            CompanionDefences.TryGetValue(comp, out var defence);
            var equipment = defence?.Equipment() ?? default;
            int evasionAtImpact = Get(Stat.EnergyShieldPctOfEvasionRatingGainedOnBlock) > 0 ? CompanionEvasionAt(comp, now) : 0;
            (uint stat, string curse) = attack.Spell
                ? (Stat.CurseOnSpellBlockLevel15ElementalWeakness, "ElementalWeakness")
                : projectileContact ? (Stat.CurseOnProjectileBlockLevel15TemporalChains, "TemporalChains")
                : !attack.Ranged && attack.Projectile is null ? (Stat.CurseOnMeleeBlockLevel15Punishment, "Punishment")
                : (0u, "");
            if (stat != 0 && m.Effects[stat] != 0 && MinionMayTarget(source)
                && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(attacker), source))
                ApplyItemCurseLocked(player, source, curse, 15, now, m.Effects.Stats, ignoresLimit: true, casterId: comp.EntityId);
            if (attack.Spell) comp.SpellBlockedAt = now;
            else comp.AttackBlockedAt = now;
            comp.OnBlockLocked?.Invoke(now);
            comp.OnBlockedHitLocked?.Invoke(attacker, source, now);
            if (m.Life < m.MaxLife && !LifeRecovery.NonLeechBlocked(key => effects[key]))
            {
                long recover = (long)m.MaxLife * Math.Max(0, m.Effects[Stat.RecoverPctOfMaximumLifeOnBlock]) / 100
                    + Math.Max(0, linkDef.ProtectiveRecoverLifeOnBlock) + effects[Stat.RecoverXLifeOnBlock] + effects[Stat.LifeGainedOnBlock];
                if (equipment.Staff && !spellHit)
                    recover += (long)m.MaxLife * Math.Max(0, Get(Stat.RecoverPctLifeWhenYouBlockAttackDamageWhileWieldingAStaff)) / 100;
                if (recover > 0)
                {
                    m.Life = (uint)Math.Min(MonsterRecoveryCeiling(m, m.Life, m.MaxLife), m.Life + recover);
                    player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
                }
            }
            if (comp.RecoverEnergyShieldLocked is { } recoverShield && m.Effects[Stat.CannotRecoverEnergyShield] == 0
                && m.Effects[Stat.NoEnergyShieldRecovery] == 0)
            {
                double recovery = Math.Max(0, Get(Stat.EnergyShieldGainedOnBlock))
                    + Math.Floor(armourAtImpact * Math.Max(0, Get(Stat.EnergyShieldPctOfArmourRatingGainedOnBlock)) / 100)
                    + (long)evasionAtImpact * Math.Max(0, Get(Stat.EnergyShieldPctOfEvasionRatingGainedOnBlock)) / 100;
                long maxShield = defence?.Shield.Maximum ?? 0;
                recovery += maxShield * Math.Max(0, Get(Stat.EnergyShieldPctGainedOnBlock)) / 100;
                if (spellHit)
                {
                    recovery += Math.Max(0, Get(Stat.RecoverXEnergyShieldOnSpellBlock));
                    if (equipment.Staff)
                        recovery += maxShield * Math.Max(0, Get(Stat.RecoverPctEnergyShieldWhenYouBlockSpellDamageWhileWieldingAStaff)) / 100;
                }
                if (recovery >= 1) recoverShield(player, (uint)Math.Min(recovery, uint.MaxValue));
            }
            if (defence is not null)
            {
                // Glancing Blows can lower a pool immediately after the block filled it.
                defence.Recovery.PoolsChanged(m, defence.Shield, now);
                if (Get(Stat.RegeneratePctArmourAsLifeOver1SecondOnBlock) is > 0 and var regen)
                    defence.Recovery.StartBlockRegen(now, armourAtImpact * regen / 100, Get);
                if (Get(Stat.KeystoneEternalYouth) == 0 && RandomRolls.Chance(Get(Stat.EnergyShieldRechargesOnBlockPct), 100, random))
                    defence.Shield.StartRecharge(now, Get);
            }
            if (comp.Ward.Broken && RandomRolls.Chance(Get(Stat.RestoreWardOnBlockPct), 100, random))
                comp.Ward.Restore();
            if (equipment.Shield && Get(Stat.IntimidateEnemiesFor4SecondsOnBlockWhileHoldingAShield) > 0
                && source is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false })
                ApplyIntimidateLocked(source, now, now + HitDebuffSeconds / source.RecipientDebuffRate,
                    Get(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), Get);
            if (actorSource) AllyReturnOnBlockLocked(player, attacker, source, effects, now, random);
            if (!glancing && effects[Stat.BaseBlockPctDamageTaken] <= 0 && effects[Stat.BlockPctDamageTakenFromElemental] <= 0)
            {
                if (actorSource && melee) AllyMeleeThornsLocked(player, attacker, source, effects, now, 0);
                RecordIncoming(false, false, 0);
                CompanionCharges.WhenHit(player, comp, effects, blocked, spellHit, false, random, now);
                ChillAttackerWhenHit();
                ApplyPunishmentOnHitLocked(player, source, now);
                return false;
            }
        }
        ApplyMercenaryStrikeContact(player, attacker, source, attack, comp.EntityId, m.Walk.Position(now), now, sequence);
        int CriticalReduction() => SelfCriticalReduction(stat => stat == Stat.CurrentPowerCharges
            ? MonsterEffectiveCharges(m, ChargeType.Power)
            : m.Effects[stat]);
        var rolled = MonsterHitAgainstAlly(player, source, attack, m, hitChance, RollHitAgainstAlly(player, source, attack, m, random, now),
            random, now, CriticalReduction, out bool critical)
            .Scale(source.Ailments.ChillDamageDealtFactor(now) * SappedDamageFactor(source, now)
                * SigilEnemyDamageFactor(player, source, now));
        // Before the hit changes the charges it reads.
        double criticalFactor = critical ? MonsterCriticalDamageFactor(source.Effects, CriticalReduction(),
            EnemyAuraStatLocked(player, source, player.Walk.Position(now), now, Stat.BaseCriticalStrikeMultiplierPlus)) : 1;
        rolled = ApplyPlaguebringerEnemyDamageLocked(player, source, rolled, now);
        int fireConversion = ActorScale.Saturate((long)source.Ignites.ActivePhysicalConversion(now)
            + NearbyEnemyPhysToFireAuraLocked(player, source.Walk.Position(now), now));
        int coldConversion = source.Effects[Stat.BaseFromEnemyPhysicalDamagePctToConvertToCold];
        int lightningConversion = source.Ailments.ShockPhysicalConversion(now);
        if (fireConversion > 0 || coldConversion > 0 || lightningConversion > 0)
        {
            var conversions = new Dictionary<uint, int>();
            AddAilmentConversions(conversions, fireConversion, coldConversion, lightningConversion);
            rolled = MonsterModEffects.ConvertHit(rolled,
                DamageStats.Conversion(conversions, Stats, attack: true));
        }
        rolled = LimitMonsterHitTypes(rolled, attack, source.Effects);
        double suppressionFactor = 1;
        bool suppressed = false;
        double fortificationFactor = CompanionFortificationHitFactorLocked(player, m, now);
        double increased = (effects[Stat.UnaffectedByShock] == 0
            ? m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) : 0)
            + m.Ailments.ChillDamageTakenPct(now) + m.Ailments.FrozenDamageTakenPct(now)
            + (double)Get(Stat.DamageTakenPlusPctFromHits)
            + (actorSource ? DamageTakenFromMonster(source, effects.Stats) : 0);
        if (spellHit || attackHit) increased += HitDebuffTaken(m, spellHit, now);
        bool targetWasFullLife = MonsterOnFullLife(m);
        if (targetWasFullLife) increased += Get(Stat.DamageTakenPlusPctOnFullLife);
        if (fullShield) increased += Get(Stat.DamageTakenPlusPctWhileEsFull);
        bool lowLifeBefore = MonsterOnLowLife(m);
        if (lowLifeBefore) increased += Get(Stat.DamageTakenPlusPctOnLowLife);
        if (area) increased += Get(Stat.AreaDamageTakenFromHitsPlusPct);
        if (spellHit && m.Effects[Stat.SpellDamageTakenPlusPctFromBlindedEnemies] is int blindedSpell and not 0
            && Blinded(player, attacker, now))
            increased += blindedSpell;
        if (!acrobatics && suppression > 0 && spellHit && !attack.CannotBeBlockedDodgedOrSuppressed
            && DamageModel.Suppresses(suppression, random, lucky: effects[Stat.SpellSuppressionChanceIsLucky] != 0,
                unlucky: false, stable: effects[Stat.LuckyOrUnluckyEffectsAreInsteadUnexciting] != 0))
        {
            suppressionFactor -= AllySuppressionEffect(effects, suppressedRecently) / 100d;
            if (actorSource) AllySuppressedSpellLocked(player, comp.EntityId, attacker, source, effects, now);
            suppressed = true;
        }
        double nonChaosTotal = 0, chaosTotal = 0;
        var mitigated = DamagePacket.Empty;
        var shifted = PlayerDamageTaken.Avoid(PlayerDamageTaken.Shift(rolled, Get), Get, random, out var avoided);
        double finalFactor = spellHit ? DamageFactor(Get(Stat.RareMonsterModSpellDamageTakenPlusPctFinal)) : 1;
        if (Get(Stat.DamageTakenPlusPctIfNotHitRecentlyFinal) is int first and not 0
            && !(CompanionDefences.TryGetValue(comp, out var history)
                && history.Recovery.Recent.Happened(StatConditions.BeenHit, now)))
            finalFactor *= DamageFactor(first);
        if (area && RandomRolls.Chance(Get(Stat.TakeHalfAreaDamageFromHitPctChance), 100, random)) finalFactor *= .5;
        if (area && RandomRolls.Chance(Get(Stat.VirtualTake20PctLessAreaDamageFromHitsPctChance), 100, random)) finalFactor *= .8;
        int ninetyChance = Get(Stat.EnemyHitsPctChanceToTreatElementalResistancesAs90Pct);
        bool ninety = ninetyChance > 0 && shifted.Components.Any(component => DamageTypes.IsElemental(component.Type))
            && RandomRolls.Chance(ninetyChance, 100, random);
        int elementalReduction = CompanionElementalReduction(m, now);
        int physReduction = Get(Stat.NoPhysicalDamageReduction) != 0 ? 0
            : effects.PhysicalReduction
                + (m.Walk.Moving(now) ? 0 : Get(Stat.PhysicalDamageReductionRatingPctWhileNotMoving))
                - CrushReduction(m, now);
        double? hitArmour = null;
        foreach (var (type, range) in shifted.Components)
        {
            if (m.Effects.IsImmuneTo(type)) continue;
            var resistance = CompanionHitResistance(m, type, now) with { Penetration = m.Effects.PreventsPenetration(type) ? 0 : Math.Max(0, MonsterPenetration(source.Effects, type)) };
            if (ninety && DamageTypes.IsElemental(type)) resistance = resistance with { Value = 90, Maximum = 90 };
            bool ignoreResistance = type == DamageType.Lightning && Get(Stat.LightningResistanceDoesNotApplyToLightingDamage) != 0;
            int value = (int)Math.Clamp(Math.Round(ignoreResistance ? range.Min
                : DamageModel.Mitigate(DamagePacket.Of(type, range.Min, range.Min), _ => resistance)[type].Min), 0, int.MaxValue);
            int share = type == DamageType.Physical ? PlayerHitMitigation.ArmourPercent(type, Get, false)
                : MinionArmourShare(effects, type, blockedAttackRecently || blockedSpellRecently);
            if (DamageTypes.IsElemental(type))
                share += BastionProtectionStat(player.Area, m, BastionPrismplateBuffRow, now);
            if (share > 0 && value > 0)
                hitArmour ??= CompanionHitArmour(comp, armourAtImpact, attackHit && !melee, now, random);
            value = PlayerHitMitigation.AfterResistance(type, value, physReduction,
                elementalReduction, (int)Math.Min(int.MaxValue, hitArmour ?? 0), share, Get(Stat.KeystoneSacredBastion) != 0,
                source.Effects[Stat.EnemyPhysReductionPctPenaltyVsHit]);
            long flat = PlayerDamageTaken.Flat(type, attackHit, Get);
            if (type == DamageType.Physical && actorSource && Get(Stat.PhysicalDamageTakenPlusVsBeasts) is int beastFlat and not 0
                && source.Variety is { } beast && MonsterModRolls.HasVarietyTag(beast.Row, "beast"))
                flat += beastFlat;
            if (spellHit) flat += (long)Get(Stat.SpellDamageTakenPlusPerBarkskinStack) * Math.Max(0, Get(Stat.CurrentBarkskinStacks));
            value = (int)Math.Clamp(value + flat, 0, int.MaxValue);
            if (type == DamageType.Physical) value = WardBreakEffects.RangedPhysical(value, attackHit && !melee, Get);
            double taken = Math.Max(0, 1 + (increased + AllyHitDebuffIncrease(m, type, now)
                + PlayerDamageTaken.IncreasedPct(type, melee, Get, spellHit, projectileContact)) / 100d);
            value = (int)Math.Clamp(Math.Round(value * linkDef.DamageTakenFactor * taken
                * suppressionFactor * fortificationFactor * finalFactor * AllyFinalHitFactor(m, type, now)
                * (blocked ? PlayerDamageTaken.BlockedPct(type, Get) / 100d : 1)), 0, int.MaxValue);
            if (value > 0 && DamageTypes.IsElemental(type) && m.Effects[Stat.BaseElementalDamageHeals] != 0)
            {
                uint lifeCeiling = MonsterRecoveryCeiling(m, m.Life, m.MaxLife);
                if (m.Life < lifeCeiling && RecoverMinionElementalDamageAsLife(m, Math.Min(value, lifeCeiling - m.Life)))
                    player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
                continue;
            }
            if (value > 0)
            {
                mitigated = mitigated.Add(type, new(value, value));
                if (type == DamageType.Chaos) chaosTotal += value;
                else nonChaosTotal += value;
            }
        }
        int nonChaosDamage = (int)Math.Clamp(Math.Round(nonChaosTotal), 0, int.MaxValue);
        int chaosDamage = (int)Math.Clamp(Math.Round(chaosTotal), 0, int.MaxValue);
        int finalDamage = (int)Math.Clamp((long)nonChaosDamage + chaosDamage, 0, int.MaxValue);
        // Preserve the typed hit before Aegis, Ward and resource routing divide it into separate payments.
        if (finalDamage > 0 && CompanionDefences.TryGetValue(comp, out var connected))
            connected.Recovery.Recoup(m, connected.Shield, mitigated, now, suppressed, critical, source.Hostile);
        double physicalRemaining = mitigated[DamageType.Physical].Min;
        if (comp.PhysicalAegis.Exists && physicalRemaining > 0)
        {
            int physMitigated = (int)Math.Clamp(Math.Round(mitigated[DamageType.Physical].Min), 0, int.MaxValue);
            int absorbedAegis = physMitigated - comp.PhysicalAegis.Absorb(physMitigated, now);
            if (absorbedAegis > 0)
            {
                nonChaosDamage = Math.Max(0, nonChaosDamage - absorbedAegis);
                physicalRemaining -= absorbedAegis;
                nonChaosTotal = Math.Max(0, nonChaosTotal - absorbedAegis);
                finalDamage = (int)Math.Clamp((long)nonChaosDamage + chaosDamage, 0, int.MaxValue);
            }
        }
        int absorbedWard = finalDamage - comp.Ward.Damage(finalDamage, now, stat => m.Effects[stat]);
        int wardNonChaos = Math.Min(nonChaosDamage, absorbedWard);
        nonChaosDamage -= wardNonChaos;
        chaosDamage -= absorbedWard - wardNonChaos;
        finalDamage -= absorbedWard;
        if (finalDamage > 0 && comp.ModifyTakenHitLocked is { } modify)
        {
            int remaining = Math.Clamp(modify(finalDamage, now), 0, finalDamage);
            chaosDamage = (int)((long)chaosDamage * remaining / finalDamage);
            nonChaosDamage = remaining - chaosDamage;
            finalDamage = remaining;
        }
        if (finalDamage > 0 && linkDef.SoulLinkEsInterceptPct > 0 && player.EnergyShield.Current > 0)
        {
            int intercept = (int)((long)finalDamage * linkDef.SoulLinkEsInterceptPct / 100);
            int remaining = player.EnergyShield.Damage(intercept, bypass: false, now);
            int absorbed = intercept - remaining;
            if (absorbed > 0) player.Frames.Area?.Life.ChangedEnergyShield(player, InstanceProtocol.LifeReasonHit);
            int fromNonChaos = Math.Min(nonChaosDamage, absorbed);
            nonChaosDamage -= fromNonChaos;
            chaosDamage = Math.Max(0, chaosDamage - (absorbed - fromNonChaos));
            finalDamage = nonChaosDamage + chaosDamage;
        }
        if (comp.IsPermanent && source.Hostile && finalDamage > 0)
        {
            var at = m.Walk.Position(now);
            if (RejuvenationTotemAt(player, at) is { } protection)
            {
                (nonChaosDamage, chaosDamage) = RedirectTotemHitLocked(protection.Owner, protection.Totem,
                    nonChaosDamage, chaosDamage, RejuvenationRedirectPct(protection.Owner, protection.Totem.Aura!),
                    AreaTime(protection.Owner), PlayerStatValues(protection.Owner));
                finalDamage = nonChaosDamage + chaosDamage;
            }
            if (finalDamage > 0)
            {
                int remaining = AbsorbFrostShield(player, at, source.Walk.Position(now), finalDamage, now);
                chaosDamage = (int)((long)chaosDamage * remaining / finalDamage);
                nonChaosDamage = remaining - chaosDamage;
                finalDamage = remaining;
            }
        }
        long lifeDamage = 0;
        if (finalDamage > 0)
        {
            uint lifeBeforeDamage = m.Life;
            if (fireHits is not null && source.Hostile && mitigated[DamageType.Fire].Min > 0)
            {
                int fire = (int)Math.Clamp(Math.Round(finalDamage * (mitigated[DamageType.Fire].Min / (nonChaosTotal + chaosTotal))), 0, finalDamage);
                if (fire > 0) fireHits.Enqueue((now, fire));
            }
            bool chaosBypasses = m.Effects[Stat.KeystoneChaosInoculation] == 0
                && m.Effects[Stat.ChaosDamageDoesNotBypassEnergyShield] == 0
                && m.Effects[Stat.VirtualChaosDamageDoesNotBypassEnergyShield] == 0
                && (Get(Stat.ChaosDamageDoesNotBypassEnergyShieldWhileNotLowLife) == 0 || MonsterOnLowLife(m));
            if ((comp.ApplyHitTypedDamageLocked ?? comp.ApplyTypedDamageLocked) is { } applyTyped)
            {
                bool bypassByBlock = m.Effects[Stat.DamageFromHitsAlwaysAndOnlyBypassesEnergyShieldWhenNotBlocked] != 0;
                if (nonChaosDamage > 0) applyTyped(player, nonChaosDamage, bypassByBlock && !blocked, now);
                if (chaosDamage > 0 && !m.Dead && m.Life > 0) applyTyped(player, chaosDamage, bypassByBlock ? !blocked : chaosBypasses, now);
            }
            else if (comp.ApplyDamageLocked is { } apply)
                apply(player, finalDamage, now);
            else
            {
                int loss = (int)Math.Min(finalDamage, (long)m.Life);
                m.Life -= (uint)loss;
                if (m.Life == 0) m.Dead = true;
                player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
            }
            lifeDamage = lifeBeforeDamage > m.Life ? lifeBeforeDamage - m.Life : 0;
        }
        if (suppressed && !m.Dead && m.Life > 0)
        {
            long recovery = Math.Max(0, Get(Stat.RecoverXLifeOnSuppressingSpell))
                + m.MaxLife * (long)Math.Max(0, Get(Stat.RecoverPctMaximumLifeOnSuppressingSpell)) / 100;
            if (recovery > 0 && m.Life < m.MaxLife && !LifeRecovery.NonLeechBlocked(Get))
            {
                m.Life = (uint)Math.Min(MonsterRecoveryCeiling(m, m.Life, m.MaxLife), m.Life + recovery);
                player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
            }
            if (Get(Stat.RecoverXEnergyShieldOnSuppressingSpell) is > 0 and var restore
                && Get(Stat.CannotRecoverEnergyShield) == 0 && Get(Stat.NoEnergyShieldRecovery) == 0)
                comp.RecoverEnergyShieldLocked?.Invoke(player, (uint)restore);
        }
        ChillAttackerWhenHit();
        RecordIncoming(finalDamage > 0, suppressed, lifeDamage);
        // One charge event per accepted hit, even when the shield and life take separate portions.
        CompanionCharges.WhenHit(player, comp, effects, blocked, spellHit, critical, random, now, suppressed);
        bool ailmentsRedirected = false;
        if (!blocked && source.Hostile && !m.Dead && m.Life > 0
            && AilmentBearerLocked(player, comp.EntityId, m.Walk.Position(now)) is { } bearer)
        {
            var landed = PlayerDamageTaken.Landed(rolled, Get, avoided);
            RedirectHitAilmentsLocked(player, bearer, attacker, source, attack, landed, RedirectedIgniteBase(player, source,
                attack, landed, criticalFactor, m.Walk.Position(now), now), critical, area, projectileContact);
            ailmentsRedirected = true;
        }
        if (!blocked && finalDamage > 0 && !m.Dead && m.Life > 0)
        {
            bool blocksAilments = ailmentsRedirected || AllyBlocksElementalAilments(source, effects, suppressed, now);
            if (!blocksAilments)
                AllyHitAilmentsLocked(player, comp.EntityId, m, source, attack, mitigated, critical, suppressedRecently, lowLifeBefore, now);
            if (!attack.Secondary)
                AllyContactDebuffsLocked(player, comp.EntityId, m, source, attack, MergeMonsterModAilments(attack.Ailments, source),
                    mitigated, spellHit, critical, now, targetWasFullLife, blocksAilments, suppressedRecently);
        }
        if (!blocked && actorSource)
        {
            // After Aegis, the remaining defences route physical and elemental damage together.
            double physical = nonChaosTotal > 0 ? nonChaosDamage * (physicalRemaining / nonChaosTotal) : 0;
            EnemyHitAllyLocked(player, attacker, source, attack, effects, finalDamage, physical, chaosDamage, now);
            if (!attack.Spell && !attack.Secondary && !MonsterDamageSuppressed(source, now))
            {
                MercenaryRelicOnAttackHitLocked(player, source, now);
                GainEnemyTraumaLocked(player, attacker, source, attack, now);
                GainMercenaryChainRage(player, attacker, source, attack, comp.EntityId, m.Walk.Position(now), now);
            }
        }
        if (actorSource && melee)
            AllyMeleeThornsLocked(player, attacker, source, effects, now, mitigated[DamageType.Physical].Min);
        if (!blocked) EnemyFortifyOnHitLocked(player, attacker, source, attack, rolled, m.MaxLife, m.Rarity, now);
        ApplyPunishmentOnHitLocked(player, source, now);
        if (!blocked && actorSource) QueueAttackHitSpellsLocked(player, attacker, source, attack, m.Walk.Position(now), now);
        // Effect-only hazards (e.g. flask meteors) have no client Actor to receive ActionHit.
        // Damage, ailments and the mercenary's life update above still apply.
        if (!actorSource) return true;
        var from = source.Walk.Position(now);
        var to = m.Walk.Position(now);
        player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionHit(attacker, 0xffff, comp.EntityId,
            flags: MonsterHitFlags(blocked, critical), kind: 0x03, code: HitCode(mitigated),
            angle: HitAngle(to.X - from.X, to.Y - from.Y)), null, comp.EntityId, m, WorldId: attacker));
        return true;
    }

    // ---- Link Skills on Permanent Mercenary (Golden Glory + Full Link Buff Effects) ----

    /// <summary>Additive Light Radius modifiers applied by Golden Glory ("Increases and Reductions to Light Radius also
    /// apply to Effect of your Link Skill Buffs on your Mercenary"). Can be negative when light radius is reduced.</summary>
    public static int AdditiveLightRadiusPct(Player player, IReadOnlyDictionary<uint, int> stats) =>
        AdditiveLightRadiusPct(player, key => stats.GetValueOrDefault(key));

    static int AdditiveLightRadiusPct(Player player, Func<uint, int> stat)
    {
        bool phased = SkillDynamic.RecordBool(SkillDynamicKey.Phasing, player.IsPhasing)
            || stat(Stat.PhaseThroughObjects) != 0;
        int mapLight = MapModsOf(player)?.Get(Stat.MapPlayerLightRadiusPlusPct) ?? 0;
        return ActorScale.Saturate((long)stat(Stat.LightRadiusPlusPct)
            + stat(Stat.LocalUniqueFlaskLightRadiusPlusPctWhileHealing)
            + (phased ? stat(Stat.LightRadiusPlusPctWhilePhased) : 0)
            + mapLight);
    }

    /// <summary>Active link currently bound to the player's companion entity, or null.</summary>
    public static LinkSkills.Link? ActiveCompanionLink(Player player, uint companionId, double now) =>
        player.PlayerLife > 0 && player.Links.On(companionId) is { } link && now < LinkEndAt(link) ? link : null;

    /// <summary>Total Link Skill Buff Effect % for a companion target, including Golden Glory's additive Light Radius
    /// modifiers when targeting the player's permanent mercenary.</summary>
    public static long LinkBuffEffectPercentForCompanion(Player player, ActiveCompanion companion,
        IReadOnlyDictionary<uint, int> casterStats)
    {
        double now = AreaTime(player);
        return LinkBuffEffectPercentForCompanion(player, companion, casterStats, ActiveCompanionLink(player, companion.EntityId, now), now);
    }

    static long LinkBuffEffectPercentForCompanion(Player player, ActiveCompanion companion,
        IReadOnlyDictionary<uint, int> casterStats, LinkSkills.Link? link, double now)
    {
        long effect = 100L
            + casterStats.GetValueOrDefault(Stat.LinkSkillBuffEffectPlusPct)
            + companion.Monster.Effects[Stat.LinkBuffEffectOnSelfPlusPct];
        if (link is not null) effect += LinkTimingEffectIncrease(player, link, key => casterStats.GetValueOrDefault(key), now);
        if (companion.IsPermanent
            && casterStats.GetValueOrDefault(Stat.LightRadiusAdditiveModifiersApplyToBuffEffectOfLinkSkillsIfLinkTargetIsYourPermanentMercenary) != 0)
            effect += AdditiveLightRadiusPct(player, casterStats);
        return Math.Max(0, effect);
    }

    internal static long LinkBuffEffectPercentForLink(Player player, LinkSkills.Link link, Func<uint, int> casterStat)
    {
        double now = AreaTime(player);
        if (link.PlayerTarget is null && player.Companion?.EntityId != link.Target && OwnedFighter(player, link.Target) is { } fighter)
            return LinkBuffPercent(player, fighter, link, casterStat, now);
        long effect = 100L + casterStat(Stat.LinkSkillBuffEffectPlusPct)
            + LinkTimingEffectIncrease(player, link, casterStat, now);
        if (link.PlayerTarget is { } peer)
            effect += PlayerStatValues(peer).GetValueOrDefault(Stat.LinkBuffEffectOnSelfPlusPct);
        else if (player.Companion is { } targetComp && targetComp.EntityId == link.Target)
        {
            effect += targetComp.Monster.Effects[Stat.LinkBuffEffectOnSelfPlusPct];
            if (targetComp.IsPermanent
                && casterStat(Stat.LightRadiusAdditiveModifiersApplyToBuffEffectOfLinkSkillsIfLinkTargetIsYourPermanentMercenary) != 0)
                effect += AdditiveLightRadiusPct(player, casterStat);
        }
        return Math.Max(0, effect);
    }

    /// <summary>Offence bonuses granted to a linked companion by Destructive Link or Flame Link (scaled by Golden Glory).</summary>
    public readonly record struct CompanionLinkOffence(int FireMin = 0, int FireMax = 0, int Ignite = 0,
        int? MainHandCrit = null, int CritMultiplier = 0, int Accuracy = 0)
    {
        // The mercenary adds these at contact after resolving the owner's link bonuses.
        public int OwnerMeleeMore { get; init; }
        public int Trauma { get; init; }
    }

    public static CompanionLinkOffence CompanionLinkOffenceAt(Player player, ActiveCompanion companion,
        IReadOnlyDictionary<uint, int> casterStats, double now)
    {
        if (ActiveCompanionLink(player, companion.EntityId, now) is not { } link) return default;
        long effect = LinkBuffEffectPercentForCompanion(player, companion, casterStats, link, now);
        if (link.EffectId == "DestructiveLink")
            return new(MainHandCrit: player.Pools.AttackCriticalStrikeChance,
                CritMultiplier: ScaledLinkStat(link, Stat.CriticalLinkGrantsBaseCriticalStrikeMultiplierPlus, effect),
                Accuracy: ScaledLinkStat(link, Stat.CriticalLinkGrantsAccuracyRatingPlusPct, effect));
        if (link.EffectId != "FlameLink") return default;
        long fromLife = (long)player.PlayerMaxLife * link.SkillStats.GetValueOrDefault(Stat.FlameLinkAddedFireDamageFromLifePct) / 100;
        int Fire(uint stat) => ActorScale.Saturate((fromLife + link.SkillStats.GetValueOrDefault(stat)) * effect / 100);
        return new(Fire(Stat.FlameLinkMinimumFireDamage), Fire(Stat.FlameLinkMaximumFireDamage),
            ScaledLinkStat(link, Stat.FlameLinkGrantsChanceToIgnitePct, effect));
    }

    /// <summary>Defence bonuses granted to a linked companion by Soul Link or Protective Link (scaled by Golden Glory).</summary>
    public readonly record struct CompanionLinkDefence(double DamageTakenFactor = 1, int SoulLinkEsInterceptPct = 0,
        int? ProtectiveBlockChance = null, int? ProtectiveMaxBlockChance = null, int ProtectiveRecoverLifeOnBlock = 0)
    {
        public CompanionLinkDefence() : this(DamageTakenFactor: 1) { }
    }

    public static CompanionLinkDefence CompanionLinkDefenceAt(Player player, ActiveCompanion companion,
        IReadOnlyDictionary<uint, int> casterStats, double now)
    {
        if (ActiveCompanionLink(player, companion.EntityId, now) is not { } link) return new();
        long effect = LinkBuffEffectPercentForCompanion(player, companion, casterStats, link, now);
        if (link.EffectId == "SoulLink")
            return new(
                DamageTakenFactor: SoulLinkDamageTaken(link, effect),
                SoulLinkEsInterceptPct: Math.Clamp(ScaledLinkStat(link,
                    Stat.SoulLinkGrantsTakePctOfHitDamageFromSoulLinkSourceEnergyShieldBeforeYou, effect), 0, 100));
        if (link.EffectId == "ProtectiveLink")
        {
            int maxBlock = Math.Clamp(player.Pools.BlockChanceMax, 0, DamageModel.BlockChanceCap);
            int block = player.Pools.AttackBlockAtMaximum ? maxBlock : player.Pools.BlockChance;
            int recover = ScaledLinkStat(link, Stat.BulwarkLinkGrantsRecoverXLifeOnBlock, effect);
            return new(ProtectiveBlockChance: block, ProtectiveMaxBlockChance: maxBlock, ProtectiveRecoverLifeOnBlock: recover);
        }
        return new();
    }
}
