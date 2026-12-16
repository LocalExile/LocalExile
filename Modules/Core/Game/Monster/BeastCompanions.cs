using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    public const string SummonBeastialUrsaEffect = "SummonBeastialUrsa";
    public const string SummonBeastialRhoaEffect = "SummonBeastialRhoa";
    public const string SummonBeastialSnakeEffect = "SummonBeastialSnake";

    public sealed record BeastKind(string EffectId, string Variety, string MinionKind);

    static readonly IReadOnlyDictionary<string, BeastKind> BeastKindsByEffect =
        new Dictionary<string, BeastKind>(StringComparer.Ordinal)
        {
            [SummonBeastialUrsaEffect] = new(SummonBeastialUrsaEffect,
                "Metadata/Monsters/DropBear/DropBearUniqueSummoned", "Summoned Ursa"),
            [SummonBeastialRhoaEffect] = new(SummonBeastialRhoaEffect,
                "Metadata/Monsters/Rhoas/RhoaUniqueSummoned", "Summoned Rhoa"),
            [SummonBeastialSnakeEffect] = new(SummonBeastialSnakeEffect,
                "Metadata/Monsters/Snake/SnakeSpitUniqueSummoned", "Summoned Cobra"),
        };

    public static BeastKind? BeastKindFor(string? effectId) =>
        effectId is not null && BeastKindsByEffect.TryGetValue(effectId, out var kind) ? kind : null;

    public static bool IsSummonBeastialCompanionEffect(string? effectId) => BeastKindFor(effectId) is not null;

    static bool IsBeastCompanionKind(string kind) =>
        BeastKindsByEffect.Values.Any(candidate => candidate.MinionKind == kind);

    static WornGrantedSkills.Grant BeastSourceIdentity(WornGrantedSkills.Grant grant) => grant;

    static bool BeastSourceEligible(Player player, WornGrantedSkills.Grant grant) =>
        CurrentGameWork
        && grant.Host != 0
        && IsSummonBeastialCompanionEffect(grant.EffectId)
        && LeagueFor(player).Rules.AllowsGemEffect(grant.EffectId)
        && !IsInactive(player, grant.Host);

    sealed class BeastCheck
    {
        public long Mutations = -1;
        public object? StatSources;
    }
    static readonly Store<Player, BeastCheck> BeastCheckedMutations = new();

    /// <summary>
    /// Reconciles the live worn grants without building CharacterPlayerStats or SupportedSkill. A missing eligible grant
    /// retires its generation irrevocably and drops pending/active ownership in the same observation.
    /// </summary>
    public static void ReconcileBeastCompanionsLocked(Player player)
    {
        var items = ItemsOf(player);
        long invMutations = items.Mutations;
        var statSources = player.StatSourcesCache;
        var check = BeastCheckedMutations.GetOrCreateValue(player);
        if (player.Beasts.Active is null && player.Beasts.Pending is null && player.Beasts.SourceGenerations.Count == 0
            && check.Mutations == invMutations && ReferenceEquals(check.StatSources, statSources))
            return;
        var live = AllWornGrantedSkillsOf(player).Where(g => BeastSourceEligible(player, g)).ToArray();
        var identities = live.Select(BeastSourceIdentity).ToHashSet();
        foreach (var stale in player.Beasts.SourceGenerations.Where(s => !identities.Contains(s.Key)).ToArray())
        {
            stale.Value.Retired = true;
            player.Beasts.SourceGenerations.Remove(stale.Key);
        }
        foreach (var grant in live)
        {
            var identity = BeastSourceIdentity(grant);
            if (!player.Beasts.SourceGenerations.TryGetValue(identity, out var owner) || owner.Retired)
                player.Beasts.SourceGenerations[identity] = new(grant);
        }

        if (player.Beasts.Active is { } active
            && (!BeastSourceGenerationCurrentLocked(player, active.Source)
                || !player.Minions.Owns(active.Id, active.Monster)
                || !player.Area.Monsters.TryGetValue(active.Id, out var held)
                || !ReferenceEquals(held, active.Monster)))
            RetireBeastCompanionLocked(player, active, AreaTime(player),
                output: ReferenceEquals(active.Area, player.Instance) && ReferenceEquals(active.Lifetime, CombatLifetime));
        if (player.Beasts.Pending is { } pending && !BeastSourceGenerationCurrentLocked(player, pending.Source))
            player.Beasts.Pending = null;
        if (player.Beasts.Active is null && player.Beasts.Pending is null && player.Beasts.SourceGenerations.Count == 0)
        {
            check.Mutations = invMutations;
            check.StatSources = statSources;
        }
    }

    static BeastCompanions.SourceGeneration? CurrentBeastSourceLocked(Player player, WornGrantedSkills.Grant grant)
    {
        ReconcileBeastCompanionsLocked(player);
        return player.Beasts.SourceGenerations.TryGetValue(BeastSourceIdentity(grant), out var owner)
            && !owner.Retired ? owner : null;
    }

    static bool BeastSourceGenerationCurrentLocked(Player player, BeastCompanions.Source source)
    {
        if (!CurrentGameWork || source.Owner.Retired) return false;
        return player.Beasts.SourceGenerations.TryGetValue(BeastSourceIdentity(source.Grant), out var owner)
            && ReferenceEquals(owner, source.Owner);
    }

    /// <summary>The actual worn source generation remains current, without rebuilding player stats.</summary>
    static bool BeastSourceCurrent(Player player, BeastCompanions.Source source)
    {
        ReconcileBeastCompanionsLocked(player);
        return BeastSourceGenerationCurrentLocked(player, source);
    }

    static readonly RuleTable<BeastCompanions.ActiveBeast, Charges.State> BeastCharges = new();

    static int BeastChargeMaximum(Player player, MonsterModEffects effects, ChargeType type) =>
        PlayerStat(player, Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0
            ? ChargeMaxima.Of(type, key => PlayerStat(player, key))
            : ChargeMaxima.Of(type, key => effects[key]);

    static void GrantBeastChargeLocked(Player player, BeastCompanions.ActiveBeast beast, ChargeType type, int amount, double now,
        bool shared = false)
    {
        if (amount <= 0 || !HasSourceValidBeastMinion(player) || !ReferenceEquals(player.Beasts.Active, beast)
            || PlayerStat(player, Stat.MinionsHaveSameNumOfChargesAsOwner) != 0) return;
        var effects = beast.Monster.Effects;
        int Get(uint key) => effects[key];
        ExpireBeastChargesLocked(player, beast, now);
        if (ActorCannotGainCharge(type, Get))
            return;
        int maximum = BeastChargeMaximum(player, effects, type);
        if (maximum <= 0) return;
        var charges = BeastCharges.GetOrCreateValue(beast);
        var limits = Charges.LimitsOf(type, Get, charges.Held(type), maximum);
        bool toMaximum = amount >= maximum
            || Get(ChargeGains.ToMaximumStat(type)) is > 0 and var chance && ChargeGains.Rolls(chance, AreaRng(player));
        if (type == ChargeType.Frenzy && Get(Stat.FrenzyChargeDurationPlusPctPerFrenzyCharge) != 0)
        {
            int after = toMaximum ? maximum : (int)Math.Min(maximum, (long)charges.Effective(type, limits) + amount);
            limits = Charges.LimitsOf(type, Get, after, maximum);
        }
        if (limits.DurationMs <= 0) return;
        var (before, count) = charges.Gain(type, Math.Min(amount, maximum), now, limits, toMaximum);
        if (!shared)
            ShareNearbyActorCharge(player.Area, beast.Monster.Walk.Position(now), type, Math.Max(1, count - before), now);
        bool reached = before < maximum && count == maximum;
        if (reached && (type == ChargeType.Power && Get(Stat.LoseAllPowerChargesOnReachingMaximumPowerCharges) != 0
            || type == ChargeType.Endurance && Get(Stat.LoseAllEnduranceChargesWhenReachingMaximum) != 0))
        {
            charges.Set(type, 0, now, limits);
            player.Area.Buffs.Clear(beast.Id, ChargeBuffs.Row(type), beast.Id);
            BeastChargeLossLocked(player, beast, type, count - limits.Minimum, now);
        }
        else if (count > 0)
            player.Area.Buffs.Set(beast.Id, new(ChargeBuffs.Row(type), beast.Id,
                U68: Buff.Seconds(charges.Remaining(type, now)), Stacks: (ushort)Math.Clamp(count, 0, ushort.MaxValue)));
        if (!reached || type != ChargeType.Power) return;
        if (Get(Stat.ShockedFor4SecondsOnReachingMaximumPowerCharges) != 0)
            beast.Monster.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 4, now, static _ => 0, Get);
        if (Get(Stat.GainFrenzyChargeOnReachingMaximumPowerCharges) != 0)
            GrantBeastChargeLocked(player, beast, ChargeType.Frenzy, 1, now);
    }

    static void LoseBeastChargesLocked(Player player, BeastCompanions.ActiveBeast beast, ChargeType type,
        int amount, double now)
    {
        if (!HasSourceValidBeastMinion(player) || PlayerStat(player, Stat.MinionsHaveSameNumOfChargesAsOwner) != 0
            || !BeastCharges.TryGetValue(beast, out var charges)) return;
        ExpireBeastChargesLocked(player, beast, now);
        var effects = beast.Monster.Effects;
        var limits = Charges.LimitsOf(type, key => effects[key], charges.Held(type), BeastChargeMaximum(player, effects, type));
        var (before, next) = charges.Lose(type, amount, limits);
        if (next == before) return;
        if (next == limits.Minimum)
        {
            charges.Set(type, 0, now, limits);
            player.Area.Buffs.Clear(beast.Id, ChargeBuffs.Row(type), beast.Id);
        }
        else
            player.Area.Buffs.Set(beast.Id, new(ChargeBuffs.Row(type), beast.Id,
                U68: Buff.Seconds(charges.Remaining(type, now)), Stacks: (ushort)Math.Min(next, ushort.MaxValue)));
        BeastChargeLossLocked(player, beast, type, before - next, now);
    }

    static void BeastChargeLossLocked(Player player, BeastCompanions.ActiveBeast beast, ChargeType type, int lost, double now)
    {
        if (lost <= 0 || type == ChargeType.Frenzy) return;
        var m = beast.Monster;
        if (type == ChargeType.Power && m.Effects[Stat.GainPowerChargePerSecondIfHaveNotLostPowerChargeRecently] != 0)
            BeastSnapshots.GetValue(beast, static b => new(b.Monster.Mods.Effects)).Clock.PowerLostAt = now;
        int Get(uint key) => m.Effects[key];
        foreach (var trigger in ChargeTriggers.OnLoss(type, lost, Get))
        {
            if (trigger.Gain is { } grant)
                GrantBeastChargeLocked(player, beast, grant.Type, grant.Count, now);
            if (trigger.Life <= 0 || LifeRecovery.NonLeechBlocked(Get)) continue;
            uint ceiling = MonsterRecoveryCeiling(m, m.Life, m.MaxLife);
            if (m.Life >= ceiling) continue;
            m.Life = (uint)Math.Min(ceiling, (long)m.Life + trigger.Life);
            if (m.Life == m.MaxLife && !KeepsMinionLifeLeech(m)) MonsterLifeLeeches.Remove(m);
            player.Minions.OutputQueue.Add(new([], null, beast.Id, m, PlayerMinions.OutputKind.Life));
        }
    }

    static void ExpireBeastChargesLocked(Player player, BeastCompanions.ActiveBeast beast, double now)
    {
        if (!BeastCharges.TryGetValue(beast, out var charges)) return;
        int Expire(ChargeType type)
        {
            int held = charges.Held(type);
            if (held <= 0 || now < charges.ExpiresAt(type)) return 0;
            var effects = beast.Monster.Effects;
            var limits = Charges.LimitsOf(type, key => effects[key], held, BeastChargeMaximum(player, effects, type));
            charges.Set(type, 0, now, limits);
            player.Area.Buffs.Clear(beast.Id, ChargeBuffs.Row(type), beast.Id);
            return Math.Max(0, Math.Min(held, limits.Maximum) - limits.Minimum);
        }
        // Drain all due clocks before a loss grants a new charge, even when two types expire together.
        int endurance = Expire(ChargeType.Endurance);
        Expire(ChargeType.Frenzy);
        int power = Expire(ChargeType.Power);
        if (endurance + (long)power == 0 || PlayerStat(player, Stat.MinionsHaveSameNumOfChargesAsOwner) != 0) return;
        BeastChargeLossLocked(player, beast, ChargeType.Endurance, endurance, now);
        BeastChargeLossLocked(player, beast, ChargeType.Power, power, now);
    }

    static int BeastChargeCount(Player player, uint id, SpawnedMonster monster, double now, ChargeType type)
    {
        if (player.Beasts.Active is not { } beast || beast.Id != id || !ReferenceEquals(beast.Monster, monster)) return 0;
        if (PlayerStat(player, Stat.MinionsHaveSameNumOfChargesAsOwner) != 0)
        {
            var limits = ChargeMaxima.LimitsOf(type, key => PlayerStat(player, key));
            var owner = player.PlayerChargeState;
            int held = owner.ExpiresAt(type) > now ? Math.Min(owner.Held(type), limits.Maximum) : 0;
            return Math.Max(held, limits.Minimum);
        }
        var effects = monster.Effects;
        int local = BeastCharges.TryGetValue(beast, out var charges) && charges.Remaining(type, now) > 0
            ? charges.Held(type) : 0;
        bool counted = effects[ChargeScaling.AllCountAsMaximum] != 0 || effects[ChargeScaling.CountAsMaximumStat(type)] != 0;
        bool hasFloor = MinionHasChargeMinimum(effects.Stats);
        if (local == 0 && !counted && !hasFloor) return 0;
        int maximum = BeastChargeMaximum(player, effects, type);
        if (counted) return maximum;
        int minimum = hasFloor ? Charges.LimitsOf(type, key => effects[key], local, maximum).Minimum : 0;
        return Math.Clamp(local, minimum, maximum);
    }

    static bool BeastGrantCurrent(Player player, WornGrantedSkills.Grant grant)
    {
        return CurrentBeastSourceLocked(player, grant) is not null;
    }

    public static bool HasSourceValidBeastMinion(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || player.Beasts.Active is not { } active) return false;
        ReconcileBeastCompanionsLocked(player);
        return BeastBodyCurrent(player, active);
    }

    // Stat evaluation must not reconcile equipment or retire a companion mid-read.
    static bool BeastBodyCurrent(Player player, BeastCompanions.ActiveBeast active) =>
        ReferenceEquals(player.Beasts.Active, active)
            && ReferenceEquals(active.Lifetime, CombatLifetime)
            && ReferenceEquals(active.Area, player.Instance)
            && player.Minions.Owns(active.Id, active.Monster)
            && player.Area.Monsters.TryGetValue(active.Id, out var held)
            && ReferenceEquals(held, active.Monster)
            && !active.Monster.Dead && active.Monster.Life > 0
            && BeastSourceGenerationCurrentLocked(player, active.Source);

    /// <summary>Rejects a stale worn-host activation before cooldown or resource payment.</summary>
    public static bool BeastCompanionAdmissionCurrent(Player player, SupportedGem gem, ushort skillId) =>
        gem.WornGrant is { } grant
        && gem.RequirementsMet
        && BeastGrantCurrent(player, grant)
        && GemSkillInstanceDisabled(player, gem.Effect, skillId) is null;

    /// <summary>Captures accepted work under the same Monsters lock that paid for it.</summary>
    public static void QueueBeastCompanionLocked(Player player, SupportedGem gem, ushort skillId, int? actionToken)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)
            || gem.WornGrant is not { } grant
            || BeastKindFor(grant.EffectId) is not { } kind
            || CurrentBeastSourceLocked(player, grant) is not { } owner) return;
        int Stat(uint key) => gem.Stats.GetValueOrDefault(key);
        int level = Stat(global::Stat.BaseDisplayMinionActorLevel);
        int limit = Stat(global::Stat.BaseNumberOfBeastMinionsAllowed);
        if (level <= 0 || limit <= 0) return;
        player.Beasts.Pending = new(new(owner), skillId, grant.EffectId, kind.Variety, kind.MinionKind,
            (byte)Math.Clamp(level, 1, 100),
            Stat(global::Stat.MinionMaximumLifePlusPct), limit, CombatLifetime, player.Instance, actionToken)
            { SkillStats = new Dictionary<uint, int>(gem.Stats) };
    }

    static void SetBeastCombatState(Player player, BeastCompanions.ActiveBeast active, GolemState.Golem combat,
        IReadOnlyDictionary<uint, int> ownerStats, double now)
    {
        if (BeastSnapshots.TryGetValue(active, out var snapshot))
        {
            combat.OnslaughtUntil = snapshot.OnslaughtUntil;
            combat.UnholyMightUntil = snapshot.UnholyMightUntil;
        }
        if (GolemStat(ownerStats, Stat.MinionsHaveSameNumOfChargesAsOwner) != 0)
        {
            combat.ChargesFollowOwner = true;
            combat.CombatCharges = new();
            foreach (var type in Charges.Types)
            {
                var limits = ChargeMaxima.LimitsOf(type, key => GolemStat(ownerStats, key));
                int count = BeastChargeCount(player, active.Id, active.Monster, now, type);
                combat.CombatCharges.Set(type, count, now, limits);
            }
        }
        else if (BeastCharges.TryGetValue(active, out var charges))
            combat.CombatCharges = charges;
    }

    sealed class BeastModifiers(MonsterModEffects initial)
    {
        // The native attack durations on the monster were computed once, at spawn.
        public readonly MonsterModEffects Initial = initial;
        public (bool Owner, int Endurance, int Frenzy, int Power) Charges;
        public int? OwnerInputs;
        public readonly MinionChargeClock Clock = new();
        public double LastChargeStep;
        public double OnslaughtUntil, UnholyMightUntil;
        public (bool Onslaught, bool UnholyMight) AppliedBuffs;
    }

    static readonly RuleTable<BeastCompanions.ActiveBeast, BeastModifiers> BeastSnapshots = new();

    static void BeastKillBuffs(Player player, BeastCompanions.ActiveBeast active,
        MonsterModEffects effects, Random random, double now)
    {
        if (!BeastBodyCurrent(player, active)) return;
        int chance = effects[Stat.ChanceToGainOnslaughtOnKillFor4SecondsPct];
        bool onslaught = chance > 0 && GameServer.Core.World.RandomRolls.Chance(chance, 100, random);
        double might = MinionKillUnholyMightSeconds(effects, random);
        if (!onslaught && might <= 0) return;
        var snapshot = BeastSnapshots.GetValue(active, static b => new(b.Monster.Mods.Effects));
        if (onslaught) snapshot.OnslaughtUntil = Math.Max(snapshot.OnslaughtUntil, now + 4);
        if (might > 0) snapshot.UnholyMightUntil = Math.Max(snapshot.UnholyMightUntil, now + might);
    }

    static int BeastOwnerInputs(Player player, IReadOnlyDictionary<uint, int> stats, double now, bool recent)
    {
        // The stat graph can mutate its dictionary in place. Avoid rebuilding the body when
        // unrelated player stats change, and include the end of the recent summon window.
        var hash = new HashCode();
        hash.Add(recent && HasRecentCreationEffects(stats));
        hash.Add(GolemStat(stats, Stat.Dexterity));
        hash.Add(SharedMinionStrength(stats));
        hash.Add(MinionPhysicalFromHelmet(player, stats));
        hash.Add(NecromanticShield(player, stats));
        hash.Add(OwnerUsedMinionSkillRecently(player, stats, now));
        hash.Add(MapModsOf(player));
        if (GolemStat(stats, Stat.MinionCriticalStrikeChancePlusPctPerMaximumPowerCharge) != 0)
            hash.Add(OwnerMaximumPowerCharges(stats));
        if (GolemStat(stats, Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0)
            foreach (var (stat, value) in ChargeMaxima.Compute(key => GolemStat(stats, key)))
                hash.Add((stat, value));
        if (GolemStat(stats, Stat.MinionsGainXPercentOfYourResistances) != 0)
            hash.Add(GolemOwnerResistancesFor(player));
        if (GolemStat(stats, Stat.MinionDamagePlusPctWhileAffectedByAHerald) != 0
            || GolemStat(stats, Stat.MinionMovementVelocityPlusPctForEachHeraldAffectingYou) != 0)
            hash.Add(MinionHeraldCount(player, stats));
        foreach (var (key, value) in stats)
            if (value != 0 && Stats.Name(key) is { } name
                && name.Contains("minion", StringComparison.Ordinal)
                && !name.StartsWith("number_of_active_", StringComparison.Ordinal))
                hash.Add((key, value));
        return hash.ToHashCode();
    }

    static void StepBeastChargeClocks(Player player, BeastCompanions.ActiveBeast beast, BeastModifiers snapshot,
        bool follows, double now)
    {
        var state = snapshot.Clock;
        double from = Math.Max(beast.SummonedAt, snapshot.LastChargeStep);
        if (now <= from) return;
        snapshot.LastChargeStep = now;
        if (follows)
        {
            state.Timers?.Reset();
            return;
        }
        var body = beast.Monster;
        if (!PrepareChargeClocks(player, state, body)) return;
        if (body.PlayerHitAt >= from && body.PlayerHitAt <= now) state.Hit(body.PlayerHitAt);
        AdvanceChargeClocks(player, body, state, from, now, false, false, (gain, at) =>
            ApplyBeastChargeGain(player, beast, gain, at));
    }

    static void RefreshBeastModifiers(Player player, BeastCompanions.ActiveBeast active, double now, bool tick = false)
    {
        ExpireBeastChargesLocked(player, active, now);
        var body = active.Monster;
        var stats = CharacterPlayerStats(player);
        var snapshot = BeastSnapshots.GetValue(active, static b => new(b.Monster.Mods.Effects));
        bool follows = GolemStat(stats, Stat.MinionsHaveSameNumOfChargesAsOwner) != 0;
        if (tick) StepBeastChargeClocks(player, active, snapshot, follows, now);
        int Count(ChargeType type) => BeastChargeCount(player, active.Id, body, now, type);
        var counts = follows || BeastCharges.TryGetValue(active, out _)
            ? (follows, Count(ChargeType.Endurance), Count(ChargeType.Frenzy), Count(ChargeType.Power))
            : default;
        int herald = BeastHeraldMovement(player, stats);
        bool recent = now < active.SummonedAt + RecentEvents.WindowSeconds;
        int? inputs = tick ? BeastOwnerInputs(player, stats, now, recent) : snapshot.OwnerInputs;
        bool changed = snapshot.OwnerInputs is int previous && inputs != previous;
        snapshot.OwnerInputs = inputs;
        var buffs = (now < snapshot.OnslaughtUntil, now < snapshot.UnholyMightUntil);
        if (!changed && snapshot.AppliedBuffs == buffs && snapshot.Charges == counts && active.HeraldMovementBonus == herald
            && (!active.RecentMovementPending || recent)) return;
        snapshot.AppliedBuffs = buffs;
        snapshot.Charges = counts;
        if (!recent) active.RecentMovementPending = false;
        active.HeraldMovementBonus = herald;
        var combat = BeastCombatInputs(active.Source, active.SourceSkill, active.MinionKind,
            active.Variety, active.SkillStats, active.Intrinsic, active.Id, body);
        combat.SummonedAt = active.SummonedAt;
        SetBeastCombatState(player, active, combat, stats, now);
        body.Mods = GolemModifiers(player, combat, stats, now) with { Mods = body.Mods.Mods };
        // Rebuild immediately so same-frame attacks and timing reads see the updated Effects.
        body.RebuildStats();
        if (!body.Dead)
        {
            double at = Math.Max(now, AreaTime(player));
            double speed = GolemWalkSpeed(combat, at, MonsterActionFactor(body, at));
            if (speed > 0 && speed != body.Walk.Speed) body.Walk.SetSpeed(speed, at);
        }
    }

    public static async Task TickBeastCompanions(Player player, double now, object? rules)
    {
        bool Current() => CurrentGameWork && ReferenceEquals(CombatLifetime, rules);
        if (!Current() || player.Closed || player.LeavingArea) return;
        ReconcileBeastCompanionsLocked(player);
        if (player.Beasts.Active is null && player.Beasts.Pending is null && player.Beasts.SourceGenerations.Count == 0)
            return;
        if (player.Beasts.Active is { } active)
        {
            bool present = player.Minions.Owns(active.Id, active.Monster)
                && ReferenceEquals(active.Area, player.Instance) && ReferenceEquals(active.Lifetime, rules)
                && player.Area.Monsters.TryGetValue(active.Id, out var held) && ReferenceEquals(held, active.Monster);
            bool keep = !InTown(player) && present && player.PlayerLife > 0 && !active.Monster.Dead && active.Monster.Life > 0
                && BeastSourceGenerationCurrentLocked(player, active.Source);
            if (!keep) RetireBeastCompanionLocked(player, active, now,
                output: ReferenceEquals(active.Area, player.Instance) && ReferenceEquals(active.Lifetime, rules));
            else RefreshBeastModifiers(player, active, now, tick: true);
        }

        if (InTown(player))
        {
            player.Beasts.Pending = null;
            return;
        }
        var pending = player.Beasts.Pending;
        if (pending is not null && !BeastPendingCurrentLocked(player, pending, rules))
        {
            player.Beasts.Pending = null;
            pending = null;
        }
        if (pending is not null)
        {
            var owned = player.Minions.All.Where(m => IsBeastCompanionKind(m.Kind)).ToArray();
            for (int i = pending.BeastLimit - 1; i < owned.Length; i++)
                RetireOwnedMinionLocked(player, owned[i], now);
        }

        if (player.Beasts.Pending is not { } summon || !Current()) return;
        if (Monsters.Find(summon.Variety) is not { Supported: true } variety)
        {
            if (ReferenceEquals(player.Beasts.Pending, summon)) player.Beasts.Pending = null;
            Console.WriteLine($"[gateway] {player.Connection.Remote} {summon.Skill}: {summon.Variety} cannot be created");
            return;
        }

        (int X, int Y) at;
        if (!Current() || !BeastPendingCurrentLocked(player, summon, rules)) return;
        at = NextToPlayer(player);
        var native = MonsterModRolls.Create(
            MonsterModRolls.Species(variety.SpeciesModsOrEmpty, AreaRng(player)), [], MonsterRarity.Normal, summon.MinionLevel);
        var prepared = BeastCombatInputs(summon.Source, summon.SkillId, summon.MinionKind, summon.Variety,
            summon.SkillStats, native.Effects);
        prepared.SummonedAt = AreaTime(player);
        var ownerStats = CharacterPlayerStats(player);
        var mods = GolemModifiers(player, prepared, ownerStats, prepared.SummonedAt);
        mods = mods with { Mods = native.Mods };
        prepared.InheritedMods = native;
        var pools = GolemPools.Calculate(Monsters, variety, summon.MinionLevel, prepared, ownerStats, mods.Effects);
        uint spawned = await SpawnMonster(player, variety, summon.MinionLevel,
            MonsterRarity.Normal, at.X, at.Y, friendly: true, mods: mods, extraStats: MinionStats,
            ownedMaximumLife: pools.MaximumLife > 0 ? pools.MaximumLife : null,
            owned: (id, m) =>
            {
                if (!Current() || !BeastPendingCurrentLocked(player, summon, rules))
                {
                    if (ReferenceEquals(player.Beasts.Pending, summon)) player.Beasts.Pending = null;
                    return;
                }
                player.Beasts.Pending = null;
                m.Aggro = true;
                if (summon.Source.EffectId == SummonBeastialUrsaEffect) m.DamageImmune = true;
                player.Minions.Add(new(id, m, summon.Skill, summon.MinionKind)
                    { Until = double.PositiveInfinity, Fights = true });
                player.Beasts.Active = new(id, m, summon.Source, summon.Skill, summon.Variety, summon.MinionKind,
                    summon.Lifetime, summon.Area)
                    {
                        SourceSkill = summon.SkillId, SkillStats = summon.SkillStats, Intrinsic = native.Effects,
                        SummonedAt = prepared.SummonedAt,
                        HeraldMovementBonus = BeastHeraldMovement(player, ownerStats),
                        RecentMovementPending = HasRecentCreationEffects(ownerStats),
                    };
                player.Minions.StatRevision++;
                MarkPlayerStats(player, PlayerStatStep.Sources);
                MarkPlayerStats(player, PlayerStatStep.Golems);
                BeastSnapshots.Add(player.Beasts.Active, new(m.Mods.Effects)
                {
                    OwnerInputs = BeastOwnerInputs(player, ownerStats, prepared.SummonedAt, recent: true),
                });
            }, ownedCurrent: () => Current() && BeastPendingCurrentLocked(player, summon, rules)
                && CanHaveOtherMinions(player) && DarkMonarchAllows("Beast", StatSourceValues(player)));
        if (Current())
        {
            if (ReferenceEquals(player.Beasts.Pending, summon)
                && (spawned == 0 || !BeastPendingCurrentLocked(player, summon, rules)))
                player.Beasts.Pending = null;
        }
        if (spawned != 0 && Current())
            Console.WriteLine($"[gateway] {player.Connection.Remote} {summon.Skill} summoned {summon.MinionKind} " +
                $"0x{spawned:x} at level {summon.MinionLevel}");
    }

    static GolemState.Golem BeastCombatInputs(BeastCompanions.Source source, ushort skillId,
        string kind, string variety, IReadOnlyDictionary<uint, int> stats, MonsterModEffects intrinsic,
        uint id = 0, SpawnedMonster? monster = null) =>
        new(id, monster!, new(source.Effect, source.EffectId, kind, variety, 0, [], false, false, IsGolem: false), skillId)
        {
            Own = new(stats), Gear = new(intrinsic.Stats), GemLevel = source.Level,
        };

    static MonsterAttack BeastAttackTiming(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, double now)
    {
        if (player.Beasts.Active is not { } active || active.Id != id
            || !ReferenceEquals(monster, active.Monster)) return attack;
        RefreshBeastModifiers(player, active, now);
        int Speed(MonsterModEffects mods) => attack.Spell ? mods.CastSpeedPct
            : mods[Stat.AttackSpeedPlusPct] + mods[Stat.AttackAndCastSpeedPlusPct];
        int extra = 0;
        if (!attack.Spell)
        {
            var combat = BeastCombatInputs(active.Source, active.SourceSkill, active.MinionKind,
                active.Variety, active.SkillStats, active.Intrinsic, id, monster);
            extra = MinionAuraStats(player, combat).GetValueOrDefault(Stat.AttackSpeedPlusPct)
                + MinionOfferingStats(player, now).GetValueOrDefault(Stat.AttackSpeedPlusPct);
        }
        double projectileSpeed = !attack.Spell && attack.Projectile is not null && attack.Effect is int effect
            && MinionSupportMatches(effect, "SupportViciousProjectiles")
            ? Math.Max(.01, 1 + GolemStat(active.SkillStats, Stat.SupportProjectileAttackSpeedPlusPctFinal) / 100d) : 1;
        // MonsterBuffedSkillSeconds still handles temporary layers relative to the current mods.
        var current = monster.Mods.Effects;
        var initial = BeastSnapshots.TryGetValue(active, out var snapshot) ? snapshot.Initial : current;
        double before = Math.Max(10, 100d + Speed(initial)), after = Math.Max(10, 100d + Speed(current));
        if (before == after && extra == 0 && projectileSpeed == 1) return attack;
        double effective = 100d + Speed(monster.Effects);
        double scale = before / after * Math.Max(10, effective) / Math.Max(10, effective + extra);
        return attack with { Seconds = Math.Max(.1, attack.Seconds * scale / projectileSpeed) };
    }

    static GolemState.Ability? BeastSupportedAttack(Player player, uint id, SpawnedMonster monster,
        MonsterAttack attack, double now, out GolemState.Golem? combat)
    {
        combat = null;
        if (player.Beasts.Active is not { } active || active.Id != id || !ReferenceEquals(active.Monster, monster)
            || monster.Variety is not { } variety) return null;
        ExpireBeastChargesLocked(player, active, now);
        combat = BeastCombatInputs(active.Source, active.SourceSkill, active.MinionKind,
            active.Variety, active.SkillStats, active.Intrinsic, id, monster);
        var ownerStats = CharacterPlayerStats(player);
        combat.Player = new(ownerStats);
        // A supported attack is rebuilt for each contact. Give it the live charge counts before
        // expanding per-charge stats, conversion gains and the inherent frenzy multiplier.
        SetBeastCombatState(player, active, combat, ownerStats, now);
        combat.RecentSkillIgnites = active.RecentSkillIgnites;
        combat.Utility = MinionOfferingStats(player, now);
        combat.SummonedAt = active.SummonedAt;
        combat.Auras = MinionAuraStats(player, combat);
        var abilities = GolemAbilities(player, variety, monster.Level, combat, ownerStats, now);
        return (attack.Effect is int effect ? abilities.FirstOrDefault(a => a.Effect == effect) : null)
            ?? abilities.FirstOrDefault(a => a.Skill == attack.SkillId)
            ?? abilities.FirstOrDefault(a => a.Attack.Spell == attack.Spell);
    }

    static bool BeastPendingCurrentLocked(Player player, BeastCompanions.PendingSummon pending, object? rules)
    {
        // The paid create may resume after equipment inventory outputs. Observe the live worn source again under the
        // Monsters lock so the retained generation map cannot admit a source that is already no longer equipped.
        ReconcileBeastCompanionsLocked(player);
        return CurrentGameWork
            && !player.Closed
            && !player.LeavingArea
            && ReferenceEquals(player.Beasts.Pending, pending)
            && ReferenceEquals(pending.Lifetime, rules)
            && ReferenceEquals(pending.Area, player.Instance)
            && player.PlayerLife > 0
            && (pending.ActionToken is not int action || PlayerActionCurrent(player, action))
            && BeastSourceGenerationCurrentLocked(player, pending.Source);
    }

    static void RetireBeastCompanionLocked(Player player, BeastCompanions.ActiveBeast active, double now, bool output)
    {
        if (ReferenceEquals(player.Beasts.Active, active))
        {
            player.Beasts.Active = null;
            player.Minions.StatRevision++;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            MarkPlayerStats(player, PlayerStatStep.Golems);
        }
        if (BeastCharges.Remove(active) && ReferenceEquals(active.Area, player.Instance))
            foreach (var type in Charges.Types)
                player.Area.Buffs.Clear(active.Id, ChargeBuffs.Row(type), active.Id);
        if (player.Minions.All.FirstOrDefault(m => m.Id == active.Id
                && ReferenceEquals(m.Monster, active.Monster)) is { } owned)
            player.Minions.Remove(owned.Id);
        RetireBeastMonsterLocked(player, active.Id, active.Monster, now, output);
    }

    static void RetireOwnedMinionLocked(Player player, PlayerMinions.Minion owned, double now, bool output = true)
    {
        var m = owned.Monster;
        bool current = player.Area.Monsters.TryGetValue(owned.Id, out var held) && ReferenceEquals(held, m);
        player.Minions.Remove(owned.Id);
        if (!current) return;
        RetireBeastMonsterLocked(player, owned.Id, m, now, output);
    }

    static void RetireBeastMonsterLocked(Player player, uint id, SpawnedMonster m, double now, bool output)
    {
        m.Aggro = false;
        m.Dead = true;
        m.Life = 0;
        player.Minions.Bodies.Add((id, m, now + 1));
        if (!output) return;
        SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
        player.Minions.OutputQueue.Add(new([], "beast companion life 0", id, m, PlayerMinions.OutputKind.Life));
    }

    static int BeastHeraldMovement(Player player, IReadOnlyDictionary<uint, int> stats) =>
        ActorScale.Saturate((long)MinionHeraldCount(player, stats) * GolemStat(stats, Stat.MinionMovementVelocityPlusPctForEachHeraldAffectingYou));
}
