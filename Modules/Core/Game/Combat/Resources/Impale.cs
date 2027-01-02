using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int ImpalerRadius = 30;

    internal readonly record struct ImpaleRules(
        ImpaleStats.Settings Base,
        int NonImpaledEffectPercent = 0,
        int ConsumeAllChance = 0,
        int DoNotConsumeHitChance = 0,
        int AdditionalImpaleChance = 0,
        int IgnorePhysReductionChance = 0,
        int OverwhelmPhysReductionPct = 0,
        int MatureEffectPercent = 0,
        int PreserveStrongestChance = 0)
    {
        public static implicit operator ImpaleRules(ImpaleStats.Settings baseSettings) => new(baseSettings);
    }

    [ThreadStatic]
    static List<ImpaleState.ReflectedStack>? s_triggeredImpales;

    // Reflected physical damage receives target physical reduction and generic damage taken once. It is neither
    // attack nor spell damage and cannot crit, penetrate, or separately grant on-hit effects/Fortification/leech.
    public static int MonsterImpaleDamage(SpawnedMonster target, double stored, double now = double.NaN) =>
        MonsterTakesMitigated(target, DamagePacket.Of(DamageType.Physical, stored, stored), spell: false, now);

    public static int MonsterImpaleDamage(SpawnedMonster target, double stored, double now,
        bool ignorePhysicalReduction, int overwhelmPhysicalReduction = 0) =>
        MonsterTakesMitigated(target, DamagePacket.Of(DamageType.Physical, stored, stored), spell: false, now,
            ignorePhysicalReduction: ignorePhysicalReduction, overwhelmPhysicalReduction: overwhelmPhysicalReduction);

    static int MonsterImpaleDamage(SpawnedMonster target, List<ImpaleState.ReflectedStack> triggered, double now, Random random)
    {
        if (triggered.Count == 0) return 0;
        double stored = 0;
        bool hasCreatorModifiers = false;
        foreach (var stack in triggered)
        {
            stored += stack.Stored;
            hasCreatorModifiers |= stack.IgnorePhysicalReductionChance > 0 || stack.OverwhelmPhysicalReductionPct > 0;
        }
        if (!hasCreatorModifiers) return MonsterImpaleDamage(target, stored, now);

        // Armour sees one reflected hit. Each creator's ignore or overwhelm applies only to that creator's share.
        double reduction = MonsterPhysicalReduction(target, stored, now);
        double afterReduction = 0;
        foreach (var stack in triggered)
        {
            bool ignore = stack.IgnorePhysicalReductionChance > 0 && RandomRolls.Chance(stack.IgnorePhysicalReductionChance, 100, random);
            afterReduction += PhysicalAfterReduction(stack.Stored, reduction, ignore, stack.OverwhelmPhysicalReductionPct);
        }
        return MonsterTakesMitigatedCore(target, DamagePacket.Of(DamageType.Physical, stored, stored), spell: false, now,
            additionalTakenPct: 0, ignorePhysicalReduction: false, random: null, physicalAfterReduction: afterReduction);
    }

    static void NotifyMonsterImpaleChanged(Player player, SpawnedMonster target)
    {
        if (target.PresentationChanged is { } notify) notify();
        else MonsterDebuffsChanged(player, target.ObjectId);
    }

    internal static (int Damage, double Reflected, bool Applied) WithImpaleHitLocked(Player player, SpawnedMonster target,
        int directDamage, DamagePacket rolled, bool critical, int sourceCriticalMultiplier,
        ImpaleRules rules, double hitMore = 1)
    {
        if (target.Invulnerable) return (directDamage, 0, false);
        if (rules.Base.Chance <= 0 && rules.ConsumeAllChance <= 0 && rules.DoNotConsumeHitChance <= 0
            && rules.PreserveStrongestChance <= 0 && target.Impale.Stacks == 0)
            return (ImpaleStats.AddReflected(directDamage, 0), 0, false);
        double physical = ImpalePhysical(rolled, critical, sourceCriticalMultiplier, hitMore);
        return ApplyPlayerImpaleContact(player, target, directDamage, physical, AreaTime(player), ProjectileWorldTime(player),
            rules, AreaRng(player));
    }

    // The physical damage an impale stores a share of: the hit's own, before the target's reduction.
    static double ImpalePhysical(DamagePacket rolled, bool critical, int sourceCriticalMultiplier, double hitMore) =>
        rolled[DamageType.Physical].Min
            * (critical ? Math.Max(0, sourceCriticalMultiplier) / 100.0 : 1) * Math.Max(0, hitMore);

    /// <summary>A Vaal Flicker Strike cut hits for no damage of its own but still sets off, and uses up, the impales
    /// already on the target. Its physical damage goes into the one impale the released wounds inflict.</summary>
    static void ReflectImpalesOnCutLocked(Player player, uint id, SpawnedMonster target, ImpaleRules rules,
        IReadOnlyDictionary<uint, int> stats, ushort skill, IReadOnlyDictionary<uint, int> skillStats)
    {
        if (target.Impale.Stacks == 0) return;
        double now = ProjectileWorldTime(player);
        int damage = ApplyPlayerImpaleContact(player, target, 0, physical: 0, AreaTime(player), now,
            rules, AreaRng(player)).Damage;
        if (damage > 0)
            DealReflectedImpaleLocked(player, ProjectilesFor(player), id, target, damage, player.Walk.Position(now), now, stats,
                playerKill: true, "Vaal Flicker Strike cut", skillStats: skillStats,
                // Reflected damage is never a critical strike, whatever the cut that set it off was.
                onKill: () => VaalFlickerKillLocked(player, skill, target, skillStats, critical: false, now));
    }

    static (int Damage, double Reflected, bool Applied) ApplyPlayerImpaleContact(Player player, SpawnedMonster target,
        int directDamage, double physical, double at, double mitigationAt, ImpaleRules rules, Random random)
    {
        if (rules.Base.Chance > 0 && player.Pools.ImpalesNearbyEnemies)
            rules = rules with { Base = rules.Base with { Applications = 6, ReapplicationDelay = 5 } };
        int beforeStacks = target.Impale.Stacks;
        var result = ApplyImpaleContact(target, directDamage, physical, at, mitigationAt, rules, random);
        if (result.Applied || target.Impale.Stacks != beforeStacks)
            NotifyMonsterImpaleChanged(player, target);
        if (result.Applied && rules.Base.ReapplicationDelay > 0)
        {
            var centre = target.Walk.Position(at);
            foreach (var (_, enemy) in player.Area.MonstersNear(centre, ImpalerRadius))
                if (!ReferenceEquals(enemy, target) && enemy is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                    && Dist(centre, enemy.Walk.Position(at)) <= ImpalerRadius
                    && InflictImpaleLocked(enemy, physical, at, rules, random))
                    NotifyMonsterImpaleChanged(player, enemy);
        }
        return result;
    }

    static bool InflictImpaleLocked(SpawnedMonster recipient, double physical, double at, ImpaleRules rules, Random random,
        bool? wasNonImpaledOverride = null)
    {
        if (physical <= 0 || rules.Base.Chance <= 0) return false;
        bool wasNonImpaled = wasNonImpaledOverride ?? recipient.Impale.LiveStacks(at) == 0;
        int effect = ActorScale.Saturate((long)rules.Base.EffectPercent + (wasNonImpaled ? rules.NonImpaledEffectPercent : 0));
        int applications = Math.Max(1, rules.Base.Applications);
        if (rules.Base.ReapplicationDelay <= 0 && rules.AdditionalImpaleChance > 0
            && RandomRolls.Chance(rules.AdditionalImpaleChance, 100, random))
            applications++;
        return recipient.Impale.TryInflict(physical, at, effect, rules.Base.Hits, rules.Base.Duration,
            applications, rules.Base.ReapplicationDelay, random, recipient.Effects[Stat.AvoidImpalePct],
            rules.IgnorePhysReductionChance, rules.OverwhelmPhysReductionPct, rules.MatureEffectPercent);
    }

    static (int Damage, double Reflected, bool Applied) ApplyImpaleContact(SpawnedMonster target, int directDamage,
        double physical, double at, double mitigationAt, ImpaleRules rules, Random random)
    {
        bool wasNonImpaled = target.Impale.LiveStacks(at) == 0;
        var triggered = s_triggeredImpales ??= [];
        bool consumeAll = rules.ConsumeAllChance > 0 && RandomRolls.Chance(rules.ConsumeAllChance, 100, random);
        bool consumeHit = !consumeAll && (rules.DoNotConsumeHitChance <= 0 || !RandomRolls.Chance(rules.DoNotConsumeHitChance, 100, random));
        bool preserveStrongest = consumeHit && !wasNonImpaled && rules.PreserveStrongestChance > 0
            && RandomRolls.Chance(rules.PreserveStrongestChance, 100, random);
        target.Impale.Trigger(at, consumeAll, consumeHit, triggered, preserveStrongest);
        int reflected = MonsterImpaleDamage(target, triggered, mitigationAt, random);
        bool applied = physical > 0 && rules.Base.Chance > 0
            && RandomRolls.Chance(rules.Base.Chance, 100, random)
            && InflictImpaleLocked(target, physical, at, rules, random, wasNonImpaled);
        return (ImpaleStats.AddReflected(directDamage, reflected), reflected, applied);
    }

    internal static ImpaleStats.Settings WeaponImpaleSettings(IReadOnlyDictionary<uint, int> stats, StatCatalog catalog,
        bool attack, IReadOnlyDictionary<uint, int>? own, SkillCatalog.Unarmed? weapon, bool critical = false,
        bool melee = false) =>
        WeaponImpaleRules(stats, catalog, attack, own, weapon, critical, melee).Base;

    internal static ImpaleRules WeaponImpaleRules(IReadOnlyDictionary<uint, int> stats, StatCatalog catalog,
        bool attack, IReadOnlyDictionary<uint, int>? own, SkillCatalog.Unarmed? weapon, bool critical = false,
        bool melee = false)
    {
        string? itemClass = weapon?.ItemClass;
        var local = weapon?.LocalSources;
        bool twoHanded = WeaponTypeDamage.TwoHanded(itemClass) || itemClass == "FishingRod";
        bool axeOrSword = WeaponTypeDamage.FamilyOf(itemClass) is "axe" or "sword" || WeaponIdentity.AllOneHandMelee(local);
        long Get(uint id) => (long)stats.GetValueOrDefault(id) + (own?.GetValueOrDefault(id) ?? 0);
        long additionalChance = (twoHanded ? Get(Stat.AttacksWithTwoHandedWeaponsImpaleOnHitPctChance) : 0)
            + (axeOrSword ? Get(Stat.ImpaleOnHitPctChanceWithAxesSwords) : 0);
        var resolved = WithRingImpaleDuration(ImpaleStats.From(stats, catalog, attack, own, local, critical, additionalChance), stats);
        long effect = (long)resolved.EffectPercent
            + (twoHanded ? Get(Stat.ImpaleInflictedByTwoHandedWeaponsDebuffEffectPlusPct) : 0);
        long nonImpaled = Get(Stat.ImpaleEffectPlusPctForImpalesInflictedOnNonImpaledEnemies)
            + (twoHanded ? Get(Stat.ImpaleEffectPlusPctForImpalesInflictedByTwoHandedWeaponsOnNonImpaledEnemies) : 0);
        long doNotConsume = Get(Stat.ImpalesDoNotConsumeHitOnHitPctChance)
            + (melee ? Get(Stat.ImpalesDoNotConsumeHitOnMeleeHitPctChance) : 0);
        return new ImpaleRules(
            resolved with { EffectPercent = (int)Math.Clamp(effect, int.MinValue, int.MaxValue) },
            NonImpaledEffectPercent: (int)Math.Clamp(nonImpaled, int.MinValue, int.MaxValue),
            ConsumeAllChance: (int)Math.Clamp(Get(Stat.ConsumeAllImpalesRemainingHitsOnHitPctChance), 0, 100),
            DoNotConsumeHitChance: (int)Math.Clamp(doNotConsume, 0, 100),
            PreserveStrongestChance: melee ? (int)Math.Clamp(Get(Stat.ImpalesDoNotConsumeHitStrongestImpaleOnMeleeHitPctChance), 0, 100) : 0,
            AdditionalImpaleChance: (int)Math.Clamp(Get(Stat.ChanceToInflictAdditionalImpalePct), 0, 100),
            IgnorePhysReductionChance: (int)Math.Clamp(Get(Stat.ImpaleHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance), 0, 100),
            OverwhelmPhysReductionPct: (int)Math.Clamp(Get(Stat.ImpalePhysReductionPctPenalty), 0, 100),
            MatureEffectPercent: ActorScale.Saturate(Get(Stat.ImpaleEffectPlusPctForImpalesPast1000Millisecond)));
    }

    static ImpaleStats.Settings WithRingImpaleDuration(ImpaleStats.Settings settings, IReadOnlyDictionary<uint, int> stats) =>
        settings with { Duration = settings.Duration * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.LocalRingImpaledDebuffDurationPlusPctFinal) / 100d) };

    // The gem's nearby effect is estimated at 2.3 m. Its stat set does not export a radius.
    const int KillingBlowImpaleRadius = 23;

    static void QueueItemKillImpaleReflectionLocked(Player player, SpawnedMonster killed, double now)
    {
        if (!killed.Hostile || !killed.Dead || killed.Impale.Stacks == 0 || player.PlayerLife == 0) return;
        var stats = CharacterPlayerStats(player);
        int chance = stats.GetValueOrDefault(Stat.KilledEnemiesApplyImpaleDamageToNearbyEnemiesOnDeathPctChance);
        if (chance <= 0) return;
        var session = ProjectilesFor(player);
        var area = player.Area;
        // Reflection can kill another impaled enemy. Queue the next wave in the same area's runtime to avoid recursion.
        session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now)), () =>
        {
            if (session.Active && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area))
                ReflectKillingBlowImpalesLocked(player, killed, chance, now, stats, playerKill: true);
        });
    }

    static void ReflectKillingBlowImpalesLocked(Player player, SpawnedMonster killed, int chance,
        double now, IReadOnlyDictionary<uint, int> stats, bool playerKill)
    {
        if (chance <= 0 || killed.Impale.Stacks == 0) return;
        killed.Impale.Expire(now);
        double stored = killed.Impale.BonusAt(now);
        if (stored <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        // The killing contact has settled. This is the reflected damage of the active impales, including one
        // inflicted by that contact. Their remaining hits stay with the corpse for a later Call of Steel.
        var centre = killed.Walk.Position(now);
        var session = ProjectilesFor(player);
        foreach (var (id, enemy) in player.Area.MonstersNear(centre, KillingBlowImpaleRadius))
        {
            if (enemy is not { Hostile: true, OwnerId: null, Dead: false, Life: > 0, Invulnerable: false, WorldHidden: false }
                || Dist(centre, enemy.Walk.Position(now)) > KillingBlowImpaleRadius) continue;
            int damage = MonsterImpaleDamage(enemy, stored, now);
            if (damage > 0)
                DealReflectedImpaleLocked(player, session, id, enemy, damage, centre, now, stats, playerKill, "killing-blow");
        }
    }

    // Reflected impale damage that is not part of a hit's own damage: applied, shown and, when it kills, settled here.
    static void DealReflectedImpaleLocked(Player player, ProjectileSession session, uint id, SpawnedMonster enemy, int damage,
        (int X, int Y) from, double now, IReadOnlyDictionary<uint, int> stats, bool playerKill, string source,
        Action? onKill = null, IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (ApplyMonsterIndirectDamageLocked(player, enemy, damage, playerStats: stats, allyAt: from,
            singleType: DamageType.Physical) is not { } hit) return;
        long at = ProjectileRuntime.Time(now);
        var enemyAt = enemy.Walk.Position(now);
        var order = HitOrder(player, player.Id);
        if (hit.Life == 0) SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
        session.World(player.Id, SecondaryHitFeedback(player.Id, id,
            HitAngle(enemyAt.X - from.X, enemyAt.Y - from.Y), killingBlow: hit.Life == 0,
            orderKey: order.Key, checkpoint: order.Hit));
        session.World(id, InstanceProtocol.LifeUpdate(id, hit.Life, orderKey: order.Key, checkpoint: order.Life),
            $"{source} impale reflection on monster 0x{id:x} for {damage}");
        if (hit.StageStarts) CommitProjectileBossStage(session, id, enemy, at);
        if (hit.Life != 0)
        {
            if (hit.Life == 1 && !playerKill) OwnedKillLocked(enemy, 1);
            return;
        }
        if (!playerKill) OwnedKillLocked(enemy, 0);
        onKill?.Invoke();
        CommitProjectileKill(session, id, enemy, at, AreaRng(player), playerKill, skillStats, meleeKill: false);
    }

    static readonly RuleTable<Player, IncomingImpale> IncomingImpales = new();
    // The map stat description gives 1.8 m, or 18 cells.
    const int MapImpaleBlastRadius = 18;
    sealed class IncomingImpale(int epoch)
    {
        public readonly int Epoch = epoch;
        public readonly ImpaleState Stacks = new();
        public int ShownStacks;
        public double ShownUntil = double.NegativeInfinity;
        public GameArea? ShownArea;
    }

    static void AddIncomingImpaleEffect(Player player, StatMap stats)
    {
        int perStack = stats.GetValueOrDefault(Stat.ImpaleEffectPlusPctPerImpaleOnYou);
        if (perStack == 0 || !IncomingImpales.TryGetValue(player, out var state)
            || state.Epoch != player.IncomingHitEpoch || player.PlayerLife == 0) return;
        var (count, _, expiry) = state.Stacks.ActivePresentation(AreaTime(player));
        if (count == 0) return;
        AddTo(stats, Stat.ImpaleDebuffEffectPlusPct, (long)count * perStack);
        StatsChangeAt(expiry, () => AreaTime(player));
    }

    static void SyncIncomingImpaleBuff(Player player, IncomingImpale state, double now)
    {
        bool deadOrChanged = player.Closed || player.LeavingArea || player.PlayerLife == 0
            || state.Epoch != player.IncomingHitEpoch;
        var (stacks, until, earliest) = deadOrChanged ? default : state.Stacks.ActivePresentation(now);
        if (stacks != state.ShownStacks || until != state.ShownUntil)
            MarkPlayerStats(player, PlayerStatStep.TailOffence);
        if (stacks == 0)
        {
            if (state.ShownStacks > 0 && ReferenceEquals(state.ShownArea, player.Area))
                player.Area.Buffs.Clear(player.Id, ImpaledBuffRow, player.Id);
            state.ShownStacks = 0;
            state.ShownUntil = double.NegativeInfinity;
            state.ShownArea = null;
            IncomingImpales.Remove(player);
            return;
        }
        if (stacks != state.ShownStacks || until != state.ShownUntil || !ReferenceEquals(state.ShownArea, player.Area))
        {
            state.ShownStacks = stacks;
            state.ShownUntil = until;
            state.ShownArea = player.Area;
            player.Area.Buffs.Set(player.Id, new(ImpaledBuffRow, player.Id,
                U68: Buff.Seconds(until - now),
                Stacks: (ushort)Math.Min(ushort.MaxValue, stacks)));
        }
        if (double.IsFinite(earliest) && earliest > now)
            PresentIn(player, earliest - now + 1e-6);
    }

    static Task SendIncomingImpale(Player player)
    {
        if (IncomingImpales.TryGetValue(player, out var state))
            SyncIncomingImpaleBuff(player, state, AreaTime(player));
        return Task.CompletedTask;
    }

    static void IncomingImpaleContactLocked(Player player, uint attacker, SpawnedMonster monster, bool attack, double physical, double at,
        (int X, int Y) center, IReadOnlyDictionary<uint, int> stats, int skillChance)
    {
        var source = monster.Effects;
        int chance = attack ? (int)Math.Clamp((long)source[Stat.MapMonstersChanceToImpalePct]
            + source[Stat.AttacksImpaleOnHitPctChance] + skillChance + stats.GetValueOrDefault(Stat.ReceivedAttackHitsHaveImpaleChancePct), 0, 100) : 0;
        IncomingImpales.TryGetValue(player, out var state);
        if (state is not null && state.Epoch != player.IncomingHitEpoch)
        {
            if (state.ShownStacks > 0 && ReferenceEquals(state.ShownArea, player.Area))
                player.Area.Buffs.Clear(player.Id, ImpaledBuffRow, player.Id);
            IncomingImpales.Remove(player);
            state = null;
        }
        if (state is null)
        {
            if (chance <= 0 || physical <= 0) return;
            state = new(player.IncomingHitEpoch);
            IncomingImpales.AddOrUpdate(player, state);
        }
        var settings = new ImpaleStats.Settings(chance, source[Stat.ImpaleDebuffEffectPlusPct]);
        var (reflected, applied) = state.Stacks.OnHit(physical, at, settings, player.IncomingHitRandom,
            stats.GetValueOrDefault(Stat.AvoidImpalePct));
        int limit = source[Stat.MapImpalesOnPlayersDetonateWhenPlayersHaveXImpaleDebuffs];
        double burst = applied && limit > 0 && state.Stacks.Stacks >= limit ? state.Stacks.Consume(at).Reflected : 0;
        SyncIncomingImpaleBuff(player, state, at);

        if (reflected > 0)
            ApplySelfHitLocked(player, DamagePacket.Of(DamageType.Physical, reflected, reflected), at,
                reflectedPhysical: true, source: monster);
        if (burst <= 0) return;
        var damage = DamagePacket.Of(DamageType.Physical, burst, burst);
        if (player.PlayerLife > 0) ApplySelfHitLocked(player, damage, at, reflectedPhysical: true, source: monster);

        var blast = new MonsterAttack(0, 0, MapImpaleBlastRadius, damage) { Secondary = true };
        DamageAlliedMinions(player);
        var instance = player.Instance;
        var area = player.Area;
        foreach (var ally in instance.Presence.PlayersExcept(player.Id))
        {
            if (ally.Closed || ally.LeavingArea || ally.PlayerLife == 0 || !ReferenceEquals(ally.Area, area)) continue;
            bool nearby = Dist(center, ally.Walk.Position(at)) <= MapImpaleBlastRadius;
            if (!nearby && ally.Golems.All.Count + ally.Reservations.Fighters.Count + ally.Summons.Fighters.Count == 0) continue;
            int epoch = ally.IncomingHitEpoch;
            // Never acquire another player's mutation gate while committing the original hit.
            ProjectilesFor(player).Enqueue(async () =>
            {
                uint mana;
                using (ProjectileMutation(ally, advance: false))
                {
                    if (!CurrentGameWork || ally.Closed || ally.LeavingArea || ally.PlayerLife == 0
                        || !ReferenceEquals(ally.Area, area) || ally.IncomingHitEpoch != epoch) return;
                    mana = ally.PlayerMana;
                    if (nearby) ApplySelfHitLocked(ally, damage, at, reflectedPhysical: true, source: monster);
                    DamageAlliedMinions(ally);
                }
                if (!nearby) return;
                await SendPlayerEnergyShield(ally);
                if (ally.PlayerMana != mana) await SendPlayerMana(ally, "mana after reflected impale detonation");
                if (ally.PlayerLife == 0)
                {
                    await PlayerDied(ally, "death from reflected impale detonation");
                    await CampaignBossHelpers.OnPlayerDiedInBossArea(ally);
                }
                else ally.Area.Life.Resend(ally);
            });
        }

        void DamageAlliedMinions(Player owner)
        {
            var targets = owner.Golems.All.Values.Concat(owner.Reservations.Fighters.Values)
                .Concat(owner.Summons.Fighters.Values).Where(g => g.Monster.Life > 0 && !g.Monster.Dead
                    && Dist(center, g.Monster.Walk.Position(at)) <= MapImpaleBlastRadius).ToArray();
            foreach (var target in targets)
                GolemTakeHitLocked(owner, target, attacker, monster, blast, at, area: true, reflectedPhysical: true);
        }
    }

    internal readonly record struct ImpaleContact(double Physical, double At, ImpaleRules Rules, Random Random)
    {
        public ImpaleContact(double physical, double at, ImpaleStats.Settings settings, Random random)
            : this(physical, at, new ImpaleRules(settings), random) { }
    }
}
