using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    sealed class GolemWanderClock { public double Next; }
    static readonly RuleTable<GolemState.Golem, GolemWanderClock> GolemWander = new();
    sealed class GolemStuckState
    {
        public double StuckSince = double.NaN, LastCheck = double.NegativeInfinity;
        public (int X, int Y) LastProgressPos;
    }
    static readonly RuleTable<GolemState.Golem, GolemStuckState> GolemStuck = new();
    sealed record GolemActionClock(int Generation, ActionTimeClock Clock, double Duration)
    {
        public (int X, int Y)? LastIcePatch;
        public IReadOnlyDictionary<uint, int>? ChillStats;
        public Queue<(double At, Action<double> Hit)>? ReaperStrikes;
        public GolemState.Action? Blight;
        public bool IsBlight;
        public bool IsEldritchEyeChannel;
        public bool ActionEndedSent;
        public int BlightPulse = 1;
        public SpectreChargeRun? Charge;
        public (int X, int Y)? ChannelAim;
        public ushort ChannelSequence;
        public int ChannelContacts;
    }

    sealed class SpectreChargeRun(GolemState.Ability ability, (int X, int Y) start, double scale)
    {
        public GolemState.Ability Ability { get; } = ability;
        public (int X, int Y) Start { get; } = start;
        public (int X, int Y) Previous = start;
        public double Scale { get; } = scale;
        public HashSet<uint> PathTargets { get; } = [];
    }

    static bool SpectreShieldCharge(int effect) => effect is 247 or 250;
    // shortcut: bound the AI's channelling time until the native AI hold condition is available.
    public const int SpectreBlightPulses = 5;
    const string GuardianSmiteEndedLog = "guardian Smite ended";
    static readonly RuleTable<GolemState.Golem, GolemActionClock> GolemActionClocks = new();
    static readonly RuleTable<GolemState.Golem, GolemActionClock> PendingFlinchTeardowns = new();

    static bool NeedsPendingFlinchTeardownLocked(GolemState.Golem g, GolemActionClock timing) =>
        !timing.ActionEndedSent
        && timing.Generation < g.Monster.ActionGeneration
        && PublishedFlinchGeneration(g.Monster) <= timing.Generation
        && (timing.Charge is not null || timing.IsBlight || timing.IsEldritchEyeChannel
            || g.Definition.Id == "AnimateGuardianAltX");

    static void EvictGolemActionClockLocked(GolemState.Golem g, GolemActionClock? timing = null)
    {
        if (timing is null) GolemActionClocks.TryGetValue(g, out timing);
        GolemActionClocks.Remove(g);
        if (timing is not null && NeedsPendingFlinchTeardownLocked(g, timing))
            PendingFlinchTeardowns.AddOrUpdate(g, timing);
    }

    static (byte[] Packet, string? Log)? TakePendingFlinchTeardownLocked(Player player, GolemState.Golem g,
        bool? lockstepPresent = null)
    {
        if (!PendingFlinchTeardowns.TryGetValue(g, out var evicted)) return null;
        PendingFlinchTeardowns.Remove(g);
        var m = g.Monster;
        if (evicted.ActionEndedSent || PublishedFlinchGeneration(m) > evicted.Generation) return null;
        if (evicted.Charge is not null || evicted.IsBlight)
        {
            evicted.ActionEndedSent = true;
            return (InstanceProtocol.ActionEnded(g.Id), null);
        }
        if (evicted.IsEldritchEyeChannel)
        {
            evicted.ChannelAim = null;
            evicted.ActionEndedSent = true;
            return ([.. InstanceProtocol.ChannelFinished(g.Id, evicted.ChannelSequence),
                .. InstanceProtocol.ActionEnded(g.Id)], null);
        }
        if (g.Definition.Id == "AnimateGuardianAltX"
            && (lockstepPresent ?? (player.Connection.LockstepClient
                || player.Frames.Players().Any(p => p.Connection.LockstepClient))))
        {
            evicted.ActionEndedSent = true;
            return (InstanceProtocol.ActionEnded(g.Id), GuardianSmiteEndedLog);
        }
        return null;
    }

    static void FlushPendingFlinchTeardownLocked(Player player, GolemState.Golem g, bool? lockstepPresent = null)
    {
        if (TakePendingFlinchTeardownLocked(player, g, lockstepPresent) is { } teardown)
            player.Minions.OutputQueue.Add(new(teardown.Packet, teardown.Log, g.Id, g.Monster, WorldId: g.Id));
    }
    static readonly RuleTable<GolemState.Ability, SupportedGem> ShatteringReleases = new();
    static readonly RuleTable<GolemState.Hazard, GolemState.Ability> LightningOrbEchoes = new();
    const int CycloneIceRadius = 4;
    const int SpectreHydraBarrage = 6040;
    const int SpectreSpectralThrow = 2927;
    const int SpectreColdFlameDash = 4977;
    const int SpectreIceShield = 2339;
    static readonly object SpectreIceShieldSource = new();
    const int SpectreEmpoweringHowl = 6262;
    static readonly object SpectreEmpoweringHowlSource = new();
    const int SpectreLightningWarp = 1288;
    const int SpectreSpark = 933;
    static bool SpectreIncaLaser(int effect) => effect is 1126 or 1127;
    static readonly RuleTable<GolemState.Golem, TimedLifeRecovery> GolemSaneRegeneration = new();

    sealed class AreaMaxRadiusCache
    {
        public int Count = -1;
        public int Version = -1;
        public int MaxRadius = 4;
    }
    static readonly RuleTable<GameArea, AreaMaxRadiusCache> AreaMaxMonsterRadii = new();

    // Caller holds the area's Monsters lock.
    static int AreaMaxMonsterRadius(GameArea area)
    {
        var cache = AreaMaxMonsterRadii.GetOrCreateValue(area);
        int count = area.Monsters.Count;
        int version = area.MonstersVersion;
        if (cache.Count != count || cache.Version != version)
        {
            int max = 4;
            foreach (var monster in area.Monsters.Values)
            {
                int size = LivingCollision.Size(monster);
                if (size > max) max = size;
            }
            cache.Count = count;
            cache.Version = version;
            cache.MaxRadius = max;
        }
        return cache.MaxRadius;
    }

    sealed class PublishedMinionSkillSignature
    {
        public byte Level;
        public int PublishedCount;
        public ushort Skill0Id;
        public int Skill0Effect;
        public long Seconds0Bits;
        public ulong Skill0StatsHash;
        public ushort BeamSkillId;
        public int BeamEffect;
        public long BeamSecondsBits;
        public ulong BeamStatsHash;
        public ulong PeersHash;
        public object? SkillsRef;
    }
    static readonly RuleTable<GolemState.Golem, PublishedMinionSkillSignature> PublishedMinionSkillSignatures = new();
    static readonly RuleTable<GolemState.Golem, object> PendingMinionSkillRefreshes = new();
    static readonly object PendingMinionSkillRefreshMarker = new();

    static bool HasLivePendingFlinchTeardownLocked(GolemState.Golem golem) =>
        PendingFlinchTeardowns.TryGetValue(golem, out var evicted)
        && !evicted.ActionEndedSent
        && PublishedFlinchGeneration(golem.Monster) <= evicted.Generation;

    static bool GolemActionInProgressLocked(GolemState.Golem golem, double now) =>
        now < golem.Monster.BusyUntil
        || now < golem.Monster.FlinchUntil
        || golem.Pending is not null
        || MonsterActionFactor(golem.Monster, now) == 0
        || (GolemActionClocks.TryGetValue(golem, out var timing)
            && (timing.Generation == golem.Monster.ActionGeneration
                || NeedsPendingFlinchTeardownLocked(golem, timing)))
        || HasLivePendingFlinchTeardownLocked(golem);

    static void EnqueueGolemSkillsChangeLocked(Player player, GolemState.Golem golem)
    {
        player.Minions.OutputQueue.Add(new(InstanceEntities.PlayerSkillsChange(golem.Id, golem.Skills, []),
            "golem abilities updated", golem.Id, golem.Monster, WorldId: golem.Id)
        { InvalidatesSkillSignature = golem });
        if (player.MinionOrigins.TryGetValue(golem.Id, out var origin))
            player.MinionOrigins[golem.Id] = origin with { Object = origin.Object with { Skills = golem.Skills } };
    }

    static void FlushPendingMinionSkillsLocked(Player player, GolemState.Golem golem, double now)
    {
        if (!PendingMinionSkillRefreshes.TryGetValue(golem, out _)) return;
        if (golem.Monster.Dead || golem.Monster.Life == 0 || !GolemCurrent(player, golem)
            || golem.Definition.Kind.StartsWith("Skitter", StringComparison.Ordinal))
        {
            PendingMinionSkillRefreshes.Remove(golem);
            return;
        }
        if (GolemActionInProgressLocked(golem, now)) return;
        PendingMinionSkillRefreshes.Remove(golem);
        EnqueueGolemSkillsChangeLocked(player, golem);
    }

    static ulong PeersMembershipHash(Player player)
    {
        if (player.Instance is not { } instance) return player.Id;
        var peers = instance.PlayersSnapshot;
        if (peers.Length == 0) return player.Id;
        ulong xor = 0, sum = 0;
        int count = 0;
        for (int i = 0; i < peers.Length; i++)
        {
            if (!InstancePresence.IsInGame(peers[i])) continue;
            ulong z = MixStatPair(peers[i].Id, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(peers[i]));
            xor ^= z;
            sum += z;
            count++;
        }
        return xor ^ (sum * 0x9e3779b97f4a7c15UL) ^ (ulong)count;
    }

    static ulong HashAbilityNativeStats(Player player, GolemState.Ability ability)
    {
        ulong xor = 0, sum = 0;
        uint count = 0;
        void AddPair(uint key, int value)
        {
            ulong z = MixStatPair(key, value);
            xor ^= z;
            sum += z;
            count++;
        }
        bool hasBehaviourVariation = false;
        foreach (var (key, value) in ability.Stats)
        {
            if (key == Stat.SkillBehaviourVariation) hasBehaviourVariation = true;
            AddPair(key, value);
        }
        foreach (var (key, value) in ability.Attack.InPlaceSkillStats())
        {
            if (key == Stat.SkillBehaviourVariation) hasBehaviourVariation = true;
            AddPair(key, value);
        }
        if (SpectreIncaLaser(ability.Effect)) AddPair(Stat.SkillRepeatCount, 0);
        if (ability.Effect is EldritchEyeChannel or EldritchEyeBeam)
        {
            var varied = WithBehaviourVariation(player, ability.Effect, []);
            for (int i = 0; i < varied.Count; i++) AddPair(0x4000_0000u ^ varied[i].Item1, varied[i].Item2);
        }
        else if (ability.Attack.Projectile is { SpellMortarRow: > 0 } spellMortar && !hasBehaviourVariation)
        {
            AddPair(Stat.SkillBehaviourVariation, spellMortar.SpellMortarRow);
        }
        foreach (var (type, range) in ability.Attack.Damage.Components)
            AddPair(0x8000_0000u + (uint)type * 2u + (ability.Attack.Spell ? 16u : 0u),
                HashCode.Combine((int)range.Min, (int)range.Max));
        return xor ^ (sum * 0x9e3779b97f4a7c15UL) ^ count;
    }

    static bool ShouldEmitMinionSkills(Player player, GolemState.Golem g, GolemState.Ability skill0,
        GolemState.Ability? beam,
        out PublishedMinionSkillSignature? pendingSignature,
        IReadOnlyList<(GolemState.Golem Golem, PublishedMinionSkillSignature? Signature)>? pending = null)
    {
        ulong peersHash = PeersMembershipHash(player);
        int publishedCount = beam is null ? 1 : 2;
        long sec0 = BitConverter.DoubleToInt64Bits(skill0.Attack.Seconds);
        ulong hash0 = HashAbilityNativeStats(player, skill0);
        ushort beamId = beam?.Skill ?? 0;
        int beamEffect = beam?.Effect ?? 0;
        long beamSec = beam is null ? 0 : BitConverter.DoubleToInt64Bits(beam.Attack.Seconds);
        ulong beamHash = beam is null ? 0 : HashAbilityNativeStats(player, beam);

        PublishedMinionSkillSignature? prev = null;
        bool foundPending = false;
        if (pending is not null)
        {
            for (int i = pending.Count - 1; i >= 0; i--)
                if (ReferenceEquals(pending[i].Golem, g))
                {
                    prev = pending[i].Signature;
                    foundPending = true;
                    break;
                }
        }
        if (!foundPending)
            prev = PublishedMinionSkillSignatures.TryGetValue(g, out var published) ? published : null;

        if (prev is not null
            && prev.Level == g.Monster.Level
            && prev.PublishedCount == publishedCount
            && prev.Skill0Id == skill0.Skill
            && prev.Skill0Effect == skill0.Effect
            && prev.Seconds0Bits == sec0
            && prev.Skill0StatsHash == hash0
            && prev.BeamSkillId == beamId
            && prev.BeamEffect == beamEffect
            && prev.BeamSecondsBits == beamSec
            && prev.BeamStatsHash == beamHash
            && ReferenceEquals(prev.SkillsRef, g.Skills)
            && prev.PeersHash == peersHash)
        {
            pendingSignature = null;
            return false;
        }

        pendingSignature = new PublishedMinionSkillSignature
        {
            Level = g.Monster.Level,
            PublishedCount = publishedCount,
            Skill0Id = skill0.Skill,
            Skill0Effect = skill0.Effect,
            Seconds0Bits = sec0,
            Skill0StatsHash = hash0,
            BeamSkillId = beamId,
            BeamEffect = beamEffect,
            BeamSecondsBits = beamSec,
            BeamStatsHash = beamHash,
            PeersHash = peersHash,
            SkillsRef = g.Skills,
        };
        return true;
    }

    static void CommitMinionSkillSignatures(List<(GolemState.Golem Golem,
        PublishedMinionSkillSignature? Signature)>? pending)
    {
        if (pending is null || pending.Count == 0) return;
        for (int i = 0; i < pending.Count; i++)
        {
            if (pending[i].Signature is { } sig)
                PublishedMinionSkillSignatures.AddOrUpdate(pending[i].Golem, sig);
            else
                PublishedMinionSkillSignatures.Remove(pending[i].Golem);
        }
        pending.Clear();
    }

    const int MaxMinionMoveOrdersPerFrame = 8;
    sealed class MinionMoveBudget
    {
        public GameArea? Area;
        public long Frame = -1;
        public int Used;
    }
    static readonly RuleTable<Player, MinionMoveBudget> MinionMoveBudgets = new();

    static bool HasMinionMoveBudget(Player player)
    {
        if (!InAreaFrame(player) || !player.Frames.Running) return true;
        var area = player.Area;
        if (area is null) return true;
        var budget = MinionMoveBudgets.GetOrCreateValue(player);
        if (!ReferenceEquals(budget.Area, area) || budget.Frame != area.Frame)
        {
            budget.Area = area;
            budget.Frame = area.Frame;
            budget.Used = 0;
        }
        return budget.Used < MaxMinionMoveOrdersPerFrame;
    }

    static void ConsumeMinionMoveBudget(Player player)
    {
        if (!InAreaFrame(player) || !player.Frames.Running) return;
        var area = player.Area;
        if (area is null) return;
        var budget = MinionMoveBudgets.GetOrCreateValue(player);
        if (!ReferenceEquals(budget.Area, area) || budget.Frame != area.Frame)
        {
            budget.Area = area;
            budget.Frame = area.Frame;
            budget.Used = 0;
        }
        budget.Used++;
    }

    static List<(uint Id, SpawnedMonster Monster)> SnapshotMonstersNear(GameArea area, (int X, int Y) centre,
        double radius, double when, bool includeNonTargetable = false)
    {
        var list = new List<(uint Id, SpawnedMonster Monster)>();
        foreach (var (id, m) in area.MonstersNear(centre, radius + AreaMaxMonsterRadius(area), when,
            includeNonTargetable))
            list.Add((id, m));
        return list;
    }

    static void BeginGolemSaneRegeneration(GolemState.Golem golem, double now)
    {
        int percent = golem.Monster.Effects[SaneHitRecovery];
        if (percent > 0) GolemSaneRegeneration.GetOrCreateValue(golem).Begin(now, 1, percent / 100d);
    }

    public static bool GolemCurrent(Player player, GolemState.Golem g) => CurrentGameWork && !player.Closed && !player.LeavingArea
        && (player.Golems.All.GetValueOrDefault(g.Id) == g || player.Reservations.Fighters.GetValueOrDefault(g.Id) == g || player.Summons.Fighters.GetValueOrDefault(g.Id) == g)
        && player.Area.Monsters.GetValueOrDefault(g.Id) == g.Monster;

    // ItemisedCorpse 84–86: every Half-remembered Goliath needs a link before its body can act.
    static bool MinionPowered(Player player, GolemState.Golem g, double now) =>
        g.Definition.Kind != "Spectre" || g.Monster.Variety?.Id is not (
            "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/SynthesisGolemLow"
            or "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/SynthesisGolemMid"
            or "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/SynthesisGolemHigh")
        || ActiveMinionLink(player, g, now) is not null;

    static PlayerWalk NewOwnedMinionWalk(Player player, GolemState.Golem g, (int X, int Y) at, double speed) =>
        g.Definition.Kind == "RagingSpirit"
            ? player.NewFlyingMonsterWalk(g.Id, at.X, at.Y, speed, LivingCollision.Size(g.Monster))
            : player.NewMonsterWalk(g.Id, at.X, at.Y, speed, LivingCollision.Size(g.Monster), false);

    // Sample between changes. Two overlapping poisons count as one ailment but grant two stacks of shield regeneration.
    static (double LifeFraction, double Shield) MinionAilmentRegeneration(SpawnedMonster m, double from, double now)
    {
        int perKind = m.Effects[Stat.LifeRegenerationPerMinutePctPerAilmentAffectingYou];
        int frozen = m.Effects[Stat.LifeRegenerationPerMinutePctWhileFrozen];
        int perStack = m.Effects[Stat.EnergyShieldRegenerationRatePerMinutePerPoisonStack];
        if (from >= now || (perKind == 0 && frozen == 0 && perStack == 0)) return default;
        var poison = perKind != 0 || perStack != 0 ? m.Poisons.ActiveSeconds(from, now) : default;
        double seconds = perKind == 0 ? 0 : poison.Poisoned + m.Bleeds.IgnitedSeconds(from, now);
        double frozenSeconds = 0;
        if (perKind != 0 || frozen != 0)
        {
            for (double at = from; at < now;)
            {
                double end = Math.Min(now, m.Ailments.NextChangeAt(at));
                if (perKind != 0)
                {
                    end = Math.Min(end, m.Ignites.NextChangeAt(at));
                    end = Math.Min(end, m.RuleAilments.NextChangeAt(at, static _ => true));
                }
                if (end <= at) break;
                var kinds = ElementalHitAilmentsOn(m, at);
                seconds += System.Numerics.BitOperations.PopCount((uint)kinds) * (end - at);
                if ((kinds & ElementalHitAilments.Freeze) != 0) frozenSeconds += end - at;
                at = end;
            }
        }
        return ((seconds * perKind + frozenSeconds * frozen) / 6000d, poison.Stacked * perStack / 60d);
    }

    public static void GolemStepLocked(Player player, GolemState.Golem g, double now) =>
        GolemStepLocked(player, g, now, playerStats: null, refreshed: false);

    internal static void GolemStepLocked(Player player, GolemState.Golem g, double now,
        IReadOnlyDictionary<uint, int>? playerStats, bool refreshed = false)
    {
        var m = g.Monster;
        if (!GolemCurrent(player, g) || m.Dead || player.PlayerLife == 0
            || m.SummonerId is not null && !SpectreChildStillOwned(player, g)) return;
        using PlayerStatScope? dotScope = playerStats is null
            && GolemHasDots(g) ? new PlayerStatScope(player, fresh: true) : null;
        var currentPlayer = playerStats ?? (dotScope is null ? g.Player : CharacterPlayerStats(player));
        // The half-second source cadence is too slow for an exact eight-second window. Re-evaluate only this golem's
        // timed modifier; the input hash leaves an unchanged actor and its ability objects untouched.
        bool expired = ExpireMinionChargesLocked(player, g, now);
        expired |= ExpireMinionLifetap(player, g, now);
        if (!refreshed || expired) RefreshGolemLocked(player, g, currentPlayer, now);
        if (m.Dead || m.Life == 0) return;
        // BuffDefinitions#6 (grace_period): minions_take_no_actions, minions_deal_no_damage, minions_cannot_be_damaged.
        if (InGracePeriod(player))
        {
            if (MinionRegeneration.TryGetValue(g, out var paused))
            {
                paused.Hit?.Take(now);
                paused.Struck?.Take(now);
                paused.Critical?.Take(now);
                paused.Savage?.Take(now);
                paused.Block?.Take(now);
                paused.Armour?.Take(now);
                paused.LifeRecoup?.Take(now);
                paused.ShieldRecoup?.Take(now);
            }
            MinionUtilityFlaskChaosDamage(g, now, factor: 0);
            g.LastStep = Math.Max(g.LastStep, now);
            return;
        }
        if (g.Definition.Kind == VolatileAnomalyFamily)
        {
            if (AfflictedSpecialMinionSurvives(player, g, now)) VolatileAnomalyStepLocked(player, g, now);
            return;
        }
        if (g.Definition.Kind == "DoedresEffigy")
        {
            if (AfflictedSpecialMinionSurvives(player, g, now)) EffigyHexesTickLocked(player, g, now);
            return;
        }
        if (g.Definition.Kind == SpectreRayTotem)
        {
            if (AfflictedSpecialMinionSurvives(player, g, now)) TickSpectreRayTotem(player, g, now);
            return;
        }
        if (SpectreGroundHex(g.Definition.Kind) is { } hex)
        {
            SpectreCurseGroundTickLocked(player, g, hex, now);
            return;
        }
        UpdateMinionFlaskDespairLocked(player, g, now);
        double oldLastStep = g.LastStep;
        double elapsed = Math.Max(0, now - oldLastStep);
        if (StepMinionChargeClocks(player, g, oldLastStep, now))
            RefreshGolemLocked(player, g, currentPlayer, now);
        double recoveryRate = MinionLifeRecoveryMultiplier(m);
        double recovery = HolyRelicRecoveryBetween(g, oldLastStep, now)
            + AdvanceMinionRecoveryFlasksLocked(player, g, oldLastStep, now);
        g.LastStep = Math.Max(oldLastStep, now);
        int Own(uint n) => GolemStat(g.Own, n);
        int Player(uint n) => GolemStat(g.Player, n);
        double PerChargeRegenPerMinute(IReadOnlyDictionary<uint, int>? source)
        {
            if (source is null || source.Count == 0) return 0;
            int endurance = GolemStat(source, Stat.LifeRegenerationRatePerMinutePctPerEnduranceCharge);
            int frenzy = GolemStat(source, Stat.LifeRegenerationRatePerMinutePctPerFrenzyCharge);
            int power = GolemStat(source, Stat.LifeRegenerationRatePerMinutePctPerPowerCharge);
            if (endurance == 0 && frenzy == 0 && power == 0) return 0;
            return (long)MinionEffectiveCharges(g, g.Player, m.Effects.Stats, ChargeType.Endurance) * endurance
                + (long)MinionEffectiveCharges(g, g.Player, m.Effects.Stats, ChargeType.Frenzy) * frenzy
                + (long)MinionEffectiveCharges(g, g.Player, m.Effects.Stats, ChargeType.Power) * power;
        }
        var inheritedShield = NecromanticShieldStats(player, g.Player);
        double regen = (g.Definition.IsGolem ? g.Definition.Kind == "Stone" ? .02 : .01 : 0) +
            (Player(Stat.MinionLifeRegenerationRatePerMinutePct) + Own(Stat.MinionLifeRegenerationRatePerMinutePct)
                + GolemStat(g.Auras, Stat.LifeRegenerationRatePerMinutePct)
                + (inheritedShield?.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct) ?? 0)
                + (MonsterOnLowLife(m)
                    ? inheritedShield?.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePctWhenOnLowLife) ?? 0 : 0)
                + PerChargeRegenPerMinute(inheritedShield)
                + (g.Definition.IsGolem ? Player(Stat.GolemLifeRegenerationPerMinutePct) : 0)) / 6000.0;
        int RecoveryStat(uint stat) => m.Effects[stat];
        if (g.Gear.Count > 0)
        {
            // All equipped minions lose the percentage stat in GolemModifiers to avoid a second regeneration tick.
            double perMinute = GolemStat(g.Gear, Stat.LifeRegenerationRatePerMinutePct);
            if (MonsterOnLowLife(m)) perMinute += GolemStat(g.Gear, Stat.LifeRegenerationRatePerMinutePctWhenOnLowLife);
            if (RecoveryStat(Stat.Strength) >= 400)
                perMinute += GolemStat(g.Gear, Stat.LifeRegenerationRatePerMinutePctWith400OrMoreStrength);
            perMinute += PerChargeRegenPerMinute(g.Gear);
            regen += perMinute / 6000d;
        }
        // Both masks scale from maximum shield, including while it is depleted.
        long shieldRegen = 0;
        if (g.MaximumShield >= 500)
        {
            regen += (long)(g.MaximumShield / 500) * RecoveryStat(Stat.LifeRegenerationRatePerMinutePctPer500MaximumEnergyShield) / 6000d;
            shieldRegen = RecoveryStat(Stat.LifeRegenerationPerMinuteIfYouHaveAtLeast500MaximumEnergyShield);
            if (g.MaximumShield >= 1000) shieldRegen += RecoveryStat(Stat.LifeRegenerationPerMinuteIfYouHaveAtLeast1000MaximumEnergyShield);
            if (g.MaximumShield >= 1500) shieldRegen += RecoveryStat(Stat.LifeRegenerationPerMinuteIfYouHaveAtLeast1500MaximumEnergyShield);
        }
        int movingFlat = RecoveryStat(Stat.LifeRegenerationPerMinuteWhileMoving);
        int movingPct = RecoveryStat(Stat.LifeRegenerationRatePerMinutePctWhileMoving);
        double movingSeconds = movingFlat == 0 && movingPct == 0 ? 0 : m.Walk.MovingSeconds(oldLastStep, now);
        var ailmentRegen = MinionAilmentRegeneration(m, oldLastStep, now);
        double flatRegen = movingFlat * movingSeconds / 60d + elapsed * (Player(Stat.MinionLifeRegenerationRatePerSecond)
            + shieldRegen / 60d
            + RecoveryStat(Stat.BaseLifeRegenerationRatePerMinute) / 60.0
            + (MonsterOnLowLife(m) ? RecoveryStat(Stat.LifeRegenerationRatePerMinuteWhileOnLowLife) / 60d : 0)
            + (m.Life < m.MaxLife ? RejuvenationMinionRegeneration(player, m, now) : 0));
        if (m.Ignites.Burning && RecoveryStat(Stat.LifeRegenerationPerMinuteWhileIgnited) is int ignitedRegen and not 0)
            flatRegen += m.Ignites.IgnitedSeconds(oldLastStep, now) * ignitedRegen / 60d;
        double proportionalRegen = ailmentRegen.LifeFraction + movingPct * movingSeconds / 6000d
            + elapsed * regen
            + Math.Max(0, Math.Min(now, g.RecallUntil) - oldLastStep) * g.RecallRate / 6000d;
        double shieldFromHits = 0;
        MinionRegeneration.TryGetValue(g, out var windows);
        if (windows is not null)
        {
            if (windows.Armour is { } armour) flatRegen += armour.Take(now);
            if (windows.Struck is { } struck)
                proportionalRegen += struck.Take(now) * RecoveryStat(Stat.LifeRegenerationRatePerMinutePctIfHaveBeenHitRecently) / 6000d;
            if (windows.Savage is { } savage)
                proportionalRegen += savage.Take(now) * RecoveryStat(Stat.GainLifeRegenerationPctPerSecondFor1SecondIfTakenSavageHit) / 100d;
            if (windows.Critical is { } critical)
                proportionalRegen += critical.Take(now) * RecoveryStat(Stat.LifeRegenerationRatePerMinutePctIfCritInPast8Seconds) / 6000d;
            if (windows.Hit is { } hit)
                shieldFromHits = hit.Take(now) * g.MaximumShield * RecoveryStat(Stat.EnergyShieldRegenerationRatePerMinutePctIfYouHaveHitAnEnemyRecently) / 6000d;
        }
        // An offering can grant block regeneration after the block itself.
        double blockedSeconds = windows?.Block?.Take(now) ??
            Math.Max(0, Math.Min(now, g.BlockedAt + RecentEvents.WindowSeconds) - Math.Max(oldLastStep, g.BlockedAt));
        if (blockedSeconds > 0)
            proportionalRegen += blockedSeconds * RecoveryStat(Stat.LifeRegenerationRatePerMinutePctIfBlockedRecently) / 6000d;
        if (GolemSaneRegeneration.TryGetValue(g, out var saneRecovery))
        {
            if (RecoveryStat(SaneHitRecovery) > 0) proportionalRegen += saneRecovery.Take(now);
            if (now >= saneRecovery.Until || RecoveryStat(SaneHitRecovery) == 0) GolemSaneRegeneration.Remove(g);
        }
        double convertedRegen = 0;
        if (PanelStats.ZealotsOath(RecoveryStat))
        {
            if (!PanelStats.LifeRegenerationBlocked(RecoveryStat) && EnergyShield.ConversionAllowed(RecoveryStat))
                convertedRegen = (flatRegen + g.MaximumShield * proportionalRegen)
                    * Math.Max(0, 1 + RecoveryStat(Stat.EnergyShieldRegenerationRatePlusPct) / 100d)
                    * Math.Max(0, 1 + RecoveryStat(Stat.EnergyShieldRecoveryRatePlusPct) / 100d);
        }
        else if (!PanelStats.LifeRegenerationBlocked(RecoveryStat)
            && RecoveryStat(Stat.LifeRecoveryFromRegenerationIsNotApplied) == 0)
        {
            double regeneration = (flatRegen + m.MaxLife * proportionalRegen)
                * Math.Max(0, 1 + RecoveryStat(Stat.LifeRegenerationRatePlusPct) / 100d);
            recovery += regeneration;
            if (g.MaximumShield > 0 && regeneration > 0 && EnergyShield.ConversionAllowed(RecoveryStat)
                && MinionHasPiousGround(player, g, now))
                convertedRegen = regeneration * Math.Max(0, 1 + RecoveryStat(Stat.EnergyShieldRecoveryRatePlusPct) / 100d);
        }
        if (g.Definition.Kind == "Spectre") recovery += SpectreLifeRecoveryLocked(player, g, elapsed, now);
        if (LifeRecovery.NonLeechBlocked(RecoveryStat)) { recovery = 0; g.Regeneration = 0; }
        // Recoup already includes the recovery rate at the time of the hit. It is not
        // regeneration and cannot be redirected by Zealot's Oath.
        double recoup = windows?.LifeRecoup?.Take(now) ?? 0;
        if (recoup > 0 && LifeRecovery.NonLeechBlocked(RecoveryStat)) recoup = 0;
        g.Regeneration = RecoveryPool.SnapWholePoint(g.Regeneration + recovery * recoveryRate + recoup);
        int heal = (int)Math.Min(int.MaxValue, g.Regeneration); g.Regeneration -= heal;
        int leechedLife = TakeMinionLifeLeech(player, g, now, recoveryRate);
        if (RecoveryStat(Stat.CannotRecoverLife) != 0) leechedLife = 0;
        heal = ActorScale.Saturate((long)heal + leechedLife);
        uint lifeCeiling = MonsterRecoveryCeiling(m, m.Life, m.MaxLife);
        if (heal > 0 && m.Life < lifeCeiling)
        {
            m.Life = (uint)Math.Min(lifeCeiling, (long)m.Life + heal);
            if (m.Life == m.MaxLife) ClearMinionLifeLeechOnFullLocked(player, g, now);
            player.Minions.OutputQueue.Add(new([], null, g.Id, m, PlayerMinions.OutputKind.Life));
        }
        if (m.Life >= lifeCeiling) g.Regeneration = 0;
        if (g.RecoveryFlasks is not null && m.Life == m.MaxLife)
            EndMinionRecoveryFlasksLocked(player, g, effect => effect.EndsWhenFull(lifeFull: true, manaFull: true));
        GolemDotsLocked(player, g, oldLastStep, now);
        if (m.Dead || m.Life == 0 || MinionInstabilityLocked(player, g, now)) return;
        if (g.Definition.Kind == "AnimatedGuardian")
        {
            if (!m.Ailments.Idle) PresentMonsterElementalAilmentsLocked(player, g.Id, m.Ailments, now);
            TickGuardianBootScorchLocked(player, g, now);
            LeaveGuardianBootGroundLocked(player, g, now);
        }
        _ = MinionFortificationAt(player, g, now);
        uint shieldCeiling = MonsterRecoveryCeiling(m, g.Shield, g.MaximumShield);
        g.ShieldPool.Advance(oldLastStep, now, name => m.Mods.Effects[name], alive: true, recoveryCeiling: shieldCeiling);
        if (ailmentRegen.Shield + shieldFromHits > 0)
            convertedRegen += (ailmentRegen.Shield + shieldFromHits) * EnergyShield.RegenerationMultiplier(RecoveryStat);
        if (MinionFlaskShieldRegeneration.TryGetValue(g, out var flaskShield))
        {
            convertedRegen += flaskShield.Take(now) * EnergyShield.RegenerationMultiplier(RecoveryStat);
            if (now >= flaskShield.Until) MinionFlaskShieldRegeneration.Remove(g);
        }
        convertedRegen += windows?.ShieldRecoup?.Take(now) ?? 0;
        if (convertedRegen > 0 && RecoveryStat(Stat.CannotRecoverEnergyShield) == 0
            && RecoveryStat(Stat.NoEnergyShieldRecovery) == 0)
            g.ShieldPool.Gain(convertedRegen, shieldCeiling);
        RecoverMinionShieldLeech(g, now);
        PublishEnergyShieldLocked(player, g);
        if (!MinionPowered(player, g, now))
        {
            ResetMinionStuck(g);
            if (GolemActionClocks.TryGetValue(g, out var unpowered) && unpowered.Charge is not null)
                EndSpectreShieldCharge(player, g, unpowered, now, rate: 1);
            bool endedChannel = StopEldritchEyeChannelLocked(player, g, now);
            bool pendingStarted = g.Pending is { Started: true } p && p.Generation == m.ActionGeneration
                && now >= m.FlinchUntil;
            bool activeUnpowered = unpowered is { Charge: null } && unpowered.Generation == m.ActionGeneration
                && now >= m.FlinchUntil;
            if (!endedChannel && unpowered is not { ActionEndedSent: true } && (pendingStarted || activeUnpowered))
            {
                if (unpowered is not null) unpowered.ActionEndedSent = true;
                player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(g.Id), null, g.Id, m, WorldId: g.Id));
            }
            g.Pending = null;
            g.Repeat = null;
            EvictGolemActionClockLocked(g, unpowered);
            if (now >= m.FlinchUntil) FlushPendingFlinchTeardownLocked(player, g);
            g.Pulses.RemoveAll(pulse => pulse.Follows);
            m.BusyUntil = now;
            FlushPendingMinionSkillsLocked(player, g, now);
            var at = m.Walk.Position(now);
            m.Walk.Order(at.X, at.Y, now);
            m.LastTarget = null;
            return;
        }
        GolemHazardsLocked(player, g, now);
        if (g.Definition.Kind == "VaalDomination") TickAscendedDominanceSunderLocked(player, g, now);
        if (g.Definition.Kind == "Clone") RefreshCloneMomentum(player, g, now);
        if (g.Definition.Kind == "Spectre") TickSpectreTimedPayloadsLocked(player, g, now);
        double actionRate = MonsterActionFactor(m, now);
        if (actionRate == 0)
        {
            ResetMinionStuck(g);
            if (GolemActionClocks.TryGetValue(g, out var interrupted) && interrupted.Charge is not null)
                EndSpectreShieldCharge(player, g, interrupted, now, rate: 1);
            if (interrupted is { Charge: null, ActionEndedSent: false }
                && interrupted.Generation == m.ActionGeneration && now >= m.FlinchUntil)
            {
                if (interrupted.IsBlight)
                {
                    interrupted.ActionEndedSent = true;
                    m.BusyUntil = now;
                    player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(g.Id), null, g.Id, m,
                        WorldId: g.Id));
                }
                else if (g.Definition.Id == "AnimateGuardianAltX"
                    && (player.Connection.LockstepClient
                        || player.Frames.Players().Any(p => p.Connection.LockstepClient)))
                {
                    interrupted.ActionEndedSent = true;
                    player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(g.Id), GuardianSmiteEndedLog, g.Id,
                        m, WorldId: g.Id));
                }
            }
            StopEldritchEyeChannelLocked(player, g, now);
            g.Pending = null; g.Repeat = null; g.Pulses.RemoveAll(p => p.Follows);
            EvictGolemActionClockLocked(g, interrupted);
            if (now >= m.FlinchUntil) FlushPendingFlinchTeardownLocked(player, g);
            if (double.IsPositiveInfinity(m.BusyUntil)) m.BusyUntil = now;
            m.Walk.Order(m.Walk.Position(now).X, m.Walk.Position(now).Y, now);
            return;
        }
        UpdateGolemActionLocked(player, g, now, actionRate);
        GolemPulsesLocked(player, g, now);
        if (g.Pending is { } pending)
        {
            if (pending.Generation != m.ActionGeneration
                || pending.Started && now >= pending.At && pending.RepeatCriticalRoll.HasValue
                    && !MinionDamageScalings.TryGetValue(pending.Ability, out _))
            {
                g.Pending = null;
                if (double.IsPositiveInfinity(m.BusyUntil)) m.BusyUntil = now;
            }
            else if (pending.Started && now >= pending.At)
            {
                g.Pending = null;
                GolemAbilityContactLocked(player, g, pending, now);
                if (g.Pending is null && pending.RepeatsRemaining > 0 && !m.Dead && pending.Generation == m.ActionGeneration)
                    g.Repeat = pending;
            }
            else return;
        }
        if (now >= m.FlinchUntil) FlushPendingFlinchTeardownLocked(player, g);
        if (now < m.BusyUntil || now < m.FlinchUntil)
        {
            ResetMinionStuck(g);
            return;
        }
        FlushPendingMinionSkillsLocked(player, g, now);
        if (RepeatMinionActionLocked(player, g, now)) return;
        if (g.Definition.Kind == LivingLightningFamily && LivingLightningAttackBudgetSpent(g))
        {
            RemoveSummonLocked(player, g, now);
            return;
        }
        double walkSpeed = GolemWalkSpeed(g, now, actionRate);
        if (Math.Abs(walkSpeed - m.Walk.Speed) >= 1e-9) m.Walk.SetSpeed(walkSpeed, now);
        var here = m.Walk.Position(now); var owner = player.Walk.Position(now);
        var (aggressive, defensive) = MinionStance(g.Own, g.Player, g.Definition.IsGolem, MinionBlockRecent(g.BlockedAt, now));
        bool follows = !player.Summons.Definitions.TryGetValue(g.Id, out var summon) || summon.Follows;
        follows |= defensive && summon?.Family != "Clone";
        bool whispers = HearsWhispers(g, now);
        if (whispers) (aggressive, defensive, follows) = (true, false, false);
        const int recallDistance = 150;
        if (follows && Dist(here, owner) > recallDistance)
        {
            ResetMinionStuck(g);
            FlushPendingFlinchTeardownLocked(player, g);
            var at = NextToPlayer(player, LivingCollision.Size(m), g.Id);
            m.Walk = NewOwnedMinionWalk(player, g, at, walkSpeed);
            m.ActionGeneration++; m.LastTarget = null;
            player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(g.Id, g.Monster, at, "golem follows owner"));
            return;
        }
        if (g.Definition.Kind == ItemHarbingerFamily)
        {
            ItemHarbingerStepLocked(player, g, here, owner, now);
            return;
        }
        if (InTown(player)) { GolemFollowLocked(player, g, owner, now); return; }
        if (g.Definition.Kind.StartsWith("Skitter", StringComparison.Ordinal))
        { SkitterStepLocked(player, g, here, owner, now, defensive); return; }
        if (g.Definition.Kind == "HolyRelic")
        { GolemFollowLocked(player, g, owner, now); return; }
        if (g.Definition.Kind == "Spectre" && TryReserveSpectreIceShield(player, g, here, now)) return;
        if (g.Definition.Kind == "Spectre" && TryReserveSpectrePrideLocked(player, g, here, now)) return;
        if (g.Definition.Kind == "Spectre" && TryReserveSpectreOverchargeLocked(player, g, here, now)) return;
        if (g.Definition.Kind == "Spectre" && TryReserveSpectreUtilityBuffLocked(player, g, here, now)) return;
        if (g.Definition.Kind == "Spectre" && !HasSpectreAura(g, now)
            && g.Abilities.FirstOrDefault(a => SpectreAuraFamily(a.Effect) is not null && GolemReady(g, a, now)) is { } aura)
        {
            GolemReserveLocked(player, g, aura, 0, null, here, now);
            return;
        }
        if (g.Definition.Kind == "Spectre" && (TryReserveSpectreMoltenShell(player, g, here, now)
            || TryReserveSpectreInfernomageBuffLocked(player, g, here, now)
            || TryReserveTurtleBoonLocked(player, g, here, owner, now))) return;
        if (ReaperConsumeLocked(player, g, now)) return;
        if (g.Definition.Id == "SummonReaperAltY")
        {
            GolemFollowLocked(player, g, owner, now);
            return;
        }
        if (g.Definition.Kind == "Carrion" && g.Definition.Special && !g.CorpseEmpowered &&
            g.Abilities.FirstOrDefault(a => a.Effect == 10801) is { } consume && GolemReady(g, consume, now))
        {
            var corpse = player.Area.MonstersNear(here, 15).FirstOrDefault(p => ScavengingCorpse(p.Value)
                && Dist(here, p.Value.Walk.Position(now)) <= 15);
            if (corpse.Value is not null)
            {
                GolemReserveLocked(player, g, consume, corpse.Key, corpse.Value, corpse.Value.Walk.Position(now), now);
                return;
            }
        }
        double aggroRange = aggressive ? Math.Max(m.AggroRange, AggressiveMinionMinimumRange) : m.AggroRange;
        // A kill can put a Guardian's weapon beyond the ordinary follow radius, right beside its next
        // target. Let it fight there up to the same distance at which we recall it to its owner.
        double ownerRange = defensive ? Math.Min(DefensiveMinionMaximumRange, aggroRange)
            : g.Definition.Id == GuardianWeaponEffect ? recallDistance : 100;
        var targetOrigin = GolemStat(g.Own, Stat.MinionTargetingUseParentLocation) != 0 ? owner : here;
        var taunter = MercenaryCryTaunter(m, now);
        bool CanTargetMonster(uint id, SpawnedMonster candidate)
        {
            if (!ValidMinionCombatTarget(player, candidate)) return false;
            if (!MonsterFlight.IsMeleeReachable(candidate))
            {
                bool reachable = false;
                for (int ai = 0; ai < g.Abilities.Count; ai++)
                {
                    var ab = g.Abilities[ai];
                    if (GolemUsable(g, ab) && GolemReady(g, ab, now) && MinionAbilityCanReach(player, candidate, ab))
                    {
                        reachable = true;
                        break;
                    }
                }
                if (!reachable) return false;
            }
            return g.Definition.Kind != "HolyArmament" || IsHolyArmamentTarget(player, g, id, candidate);
        }

        (uint Key, SpawnedMonster? M, (int X, int Y) At) target = default;
        if (taunter?.Binding is { Area: var taunterArea, Id: var taunterId } && ReferenceEquals(taunterArea, player.Area)
            && player.Area.Monsters.TryGetValue(taunterId, out var liveTaunter) && ReferenceEquals(liveTaunter, taunter)
            && CanTargetMonster(taunterId, liveTaunter))
        {
            target = (taunterId, liveTaunter, liveTaunter.Walk.Position(now));
        }
        else if (!whispers && player.Summons.SignalledPrey is { } prey && now < prey.Until
            && player.Area.Monsters.TryGetValue(prey.Id, out var preyMonster)
            && ReferenceEquals(preyMonster, prey.Monster)
            && IsPrey(player, g.Own, prey.Id, preyMonster, now)
            && CanTargetMonster(prey.Id, preyMonster))
        {
            target = (prey.Id, preyMonster, preyMonster.Walk.Position(now));
        }
        else
        {
            bool limitOwner = follows || defensive;
            double bestDist = double.MaxValue;
            foreach (var (id, candidate) in player.Area.MonstersNear(targetOrigin, aggroRange, now))
            {
                if (!CanTargetMonster(id, candidate)) continue;
                var at = candidate.Walk.Position(now);
                double dOrigin = Dist(at, targetOrigin);
                if (dOrigin > aggroRange || (limitOwner && Dist(at, owner) > ownerRange)) continue;
                if (dOrigin < bestDist)
                {
                    bestDist = dOrigin;
                    target = (id, candidate, at);
                }
            }
        }
        if (target.M is null) { if (follows) GolemFollowLocked(player, g, owner, now); return; }
        g.Target = target.Key;
        double distance = Dist(target.At, here);
        if (aggressive && g.Definition.Id == "SummonSkeletons"
            && g.Abilities.FirstOrDefault(a => IsSkeletonDashEffect(a.Effect)) is { } dash && GolemReady(g, dash, now)
            && g.Abilities.FirstOrDefault(a => a.Effect == 406) is { } swing
            && distance > swing.Attack.Range + LivingCollision.Size(target.M) && distance <= dash.Attack.Range)
        {
            double fraction = Math.Max(0, swing.Attack.Range - 1) / distance;
            var landing = ((int)Math.Round(target.At.X + (here.X - target.At.X) * fraction),
                (int)Math.Round(target.At.Y + (here.Y - target.At.Y) * fraction));
            if (GolemDashPath(player, m, here, landing))
            {
                GolemReserveLocked(player, g, dash, 0, null, landing, now);
                return;
            }
        }
        if (g.Definition.Kind == "Reaper"
            && g.Abilities.FirstOrDefault(a => a.Effect == 10583) is { } reaperDash && GolemReady(g, reaperDash, now)
            && g.Abilities.FirstOrDefault(a => a.Effect == 590) is { } reaperStrike
            && distance > reaperStrike.Attack.Range + LivingCollision.Size(target.M) && distance <= reaperDash.Attack.Range)
        {
            double fraction = Math.Max(0, reaperStrike.Attack.Range - 1) / distance;
            var landing = ((int)Math.Round(target.At.X + (here.X - target.At.X) * fraction),
                (int)Math.Round(target.At.Y + (here.Y - target.At.Y) * fraction));
            if (GolemDashPath(player, m, here, landing))
            {
                GolemReserveLocked(player, g, reaperDash, target.Key, target.M, landing, now);
                return;
            }
        }
        bool spectre = g.Definition.Kind == "Spectre";
        bool pairedCannibal = spectre && CannibalEmpowered(player, g, now);
        KeyValuePair<uint, SpawnedMonster> cremationCorpse = default;
        if (pairedCannibal && g.Abilities.FirstOrDefault(a => a.Effect == CannibalCremation) is { } cremation
            && GolemReady(g, cremation, now))
        {
            var nearbyCorpses = new List<(uint Id, SpawnedMonster Corpse)>();
            MonsterSkills.CollectCorpsesNear(player.Area, here, cremation.Attack.Range, now, nearbyCorpses);
            double bestCorpseDist = double.MaxValue;
            uint bestCorpseId = uint.MaxValue;
            for (int ci = 0; ci < nearbyCorpses.Count; ci++)
            {
                var (cid, corpse) = nearbyCorpses[ci];
                if (!ScavengingCorpse(corpse)) continue;
                var cat = corpse.Walk.Position(now);
                if (Dist(here, cat) > cremation.Attack.Range) continue;
                double dTarget = Dist(cat, target.At);
                if (dTarget < bestCorpseDist || (dTarget == bestCorpseDist && cid < bestCorpseId))
                {
                    bestCorpseDist = dTarget;
                    bestCorpseId = cid;
                    cremationCorpse = new(cid, corpse);
                }
            }
        }
        int targetRadius = Math.Max(0, LivingCollision.Size(target.M));
        if (spectre && distance > (m.Variety?.AttackRange ?? 8) + targetRadius
            && g.Abilities.FirstOrDefault(a => a.Effect == SpectrePhaseRun && GolemReady(g, a, now)
                && GolemUsable(g, a)) is { } phaseRun)
        {
            GolemReserveLocked(player, g, phaseRun, 0, null, here, now);
            return;
        }
        bool clearShot = MinionHasClearShot(player, here, target.At, targetRadius);
        static bool CanHitFromHere(GolemState.Ability a, bool clearShot) =>
            clearShot || a.Attack.Ranged && a.Projectile is not { Lobbed: false } || !a.Attack.Ranged && a.Attack.Damage.MaxTotal == 0;
        // Conversion followed by Brutality can leave a real weapon with no legal damage types.
        // It still has its basic strike. Do not manufacture physical damage or bypass line of sight.
        var ability = g.Abilities.Where(a => (g.Definition.IsGolem || a.Attack.Damage.MaxTotal > 0
                || g.Definition.Kind == "AnimatedWeapon" && a.Effect == 406 && clearShot
                || g.Definition.Kind == "Reaper" && a.Effect == 8231
                || spectre && SpectreUtilityAction(a.Effect) || AscendedSentinelTrigger(a.Effect))
                && MinionAbilityCanReach(player, target.M, a)
                && a.Effect is not (9927 or 9928)
                && (!AscendedDominanceTeleport(a.Effect)
                    || distance > GolemStat(a.Stats, Stat.TeleportAdditionalDistanceBetweenSelfAndTarget) + targetRadius)
                && GolemUsable(g, a) && GolemReady(g, a, now)
                && (a.Effect != CannibalCremation || cremationCorpse.Value is not null)
                && (!spectre || SpectreActionAllowed(player, g, a, defensive, pairedCannibal, distance) && SpectreCanSpendLife(g, a))
                && (a.Effect == CannibalCremation || distance <= a.Attack.Range + LivingCollision.Size(target.M)
                    && CanHitFromHere(a, clearShot)))
            .OrderByDescending(a => a.Effect is NavalCannonFire or SlashingHorrorEnrage or SpectreUnrighteousFire
                or PaleSeraphimStabWeb or PaleSeraphimSkyStab).ThenByDescending(a => a.Cooldown > 0)
            .ThenByDescending(a => a.Effect is 324 or 10800 || AscendedAbsolutionCascade(a.Effect) && g.Combo == 0
                || a.Effect == NeedleHorrorRainOfSpines && m.ActionGeneration % 2 == 0)
            .ThenBy(a => spectre && IsSpectreBasicMelee(a.Effect)).FirstOrDefault();
        if (g.Definition.Kind == "Spectre"
            && g.Abilities.FirstOrDefault(a => CanUseSpectreSummon(player, g, a, distance, now)) is { } summonAbility)
        {
            GolemReserveLocked(player, g, summonAbility, target.Key, target.M, target.At, now);
            return;
        }
        if (g.Definition.Kind == "Spectre"
            && g.Abilities.FirstOrDefault(a => SpectreChargeRoar(g, a.Effect) is not null && GolemReady(g, a, now)) is { } roar)
        {
            GolemReserveLocked(player, g, roar, 0, null, here, now);
            return;
        }
        if (g.Definition.Kind == "Spectre" && TryReserveWarlordImmortalCallLocked(player, g, here, now)) return;
        if (ability is null)
        {
            if (spectre && defensive && SpectreVarietyStartsWith(g, SerpentWarrior)
                && g.Abilities.FirstOrDefault(a => SpectreShoulderMortar(a.Effect)) is { } mortar
                && GolemStat(mortar.Stats, Stat.ProjectileMinimumRange) is > 0 and var minimum && distance < minimum)
            {
                double dx = distance == 0 ? 1 : (here.X - target.At.X) / distance;
                double dy = distance == 0 ? 0 : (here.Y - target.At.Y) / distance;
                var retreat = (target.At.X + (int)Math.Round(dx * (minimum + 3)), target.At.Y + (int)Math.Round(dy * (minimum + 3)));
                if (Dist(owner, retreat) <= ownerRange) GolemMoveLocked(player, g, retreat, now);
                return;
            }
            double range = g.Abilities.Where(a => GolemUsable(g, a)
                && (!spectre || SpectreActionAllowed(player, g, a, defensive, pairedCannibal, distance))).Select(a => a.Attack.Range).DefaultIfEmpty(8).Min();
            double desiredRatio = distance > 0 ? (clearShot ? Math.Max(0, range - 2) / distance : 0) : 0;
            double f = Math.Clamp(desiredRatio, 0, 1);
            var stepTo = ((int)Math.Round(target.At.X + (here.X - target.At.X) * f),
                (int)Math.Round(target.At.Y + (here.Y - target.At.Y) * f));
            GolemMoveLocked(player, g, stepTo, now, fallbackToOwner: follows ? owner : null);
            CheckMinionStuckLocked(player, g, here, follows && stepTo != here && Dist(here, owner) > 10, now);
            return;
        }
        if (ability.Effect == 10802 && g.Combo >= 3)
            ability = ability with { Attack = ability.Attack with { Seconds = ability.Attack.Seconds / Math.Max(.1,
                1 + GolemStat(ability.Stats, Stat.BoneGolemAttackSpeedPlusPctFinalAfterThirdComboIndex) / 100.0) } };
        if (ability.Effect is MonsterSkills.ProximityShieldEffect or SpectreUnrighteousFire or SpectreDischarge or SpectreBladeVortex)
            GolemReserveLocked(player, g, ability, 0, null, here, now);
        else if (ability.Effect == CannibalCremation)
            GolemReserveLocked(player, g, ability, cremationCorpse.Key, cremationCorpse.Value,
                cremationCorpse.Value.Walk.Position(now), now);
        else GolemReserveLocked(player, g, ability, target.Key, target.M, target.At, now);
    }

    static bool GolemDashPath(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) to) =>
        ClientPathfinder.LineBelow(from, to, (x, y) =>
            player.Layout.WalkableFor(x, y, LivingCollision.Size(m)) && !player.Barrier.Contains((x, y)) ? 0 : 1, 1);

    const int NeedleHorrorRainOfSpines = 1354;

    // Standard skeletons carry 10844 (MonsterQuickDodgeRunUnarmed); Statue/Mannequin skins carry 10857 (MonsterQuickDodgeRun).
    static bool IsSkeletonDashEffect(int effect) => effect is 10844 or 10857;

    static bool GolemUsable(GolemState.Golem g, GolemState.Ability a) =>
        g.Definition.Kind == "Phantasm" ? a.Effect is 9427 or 9428
        : g.Definition.Kind == "Absolution" ? a.Effect is 11994 or 11995
        : g.Definition.Kind == "VaalAbsolution" ? a.Effect is not (AscendedAbsolutionDelayedBlast or AscendedAbsolutionEmerge)
        : g.Definition.Kind == "VaalDomination" ? a.Effect is not (AscendedDominanceSlam or AscendedDominanceCelestialSlam)
        : g.Definition.Kind == "AnimatedGuardian" ? a.Effect == (g.Definition.Id == "AnimateGuardianAltX" ? 9638 : 406)
        : g.Definition.Kind == "Zombie" ? g.Definition.Id switch
        {
            "RaiseZombieAltX" => a.Effect == 406 || IsMonsterSlamEffect(a.Effect),
            "RaiseZombieAltY" => a.Effect == 7133,
            _ => a.Effect == 406,
        } : a.Effect switch
    {
        4839 or 5026 or 5268 or MeatsackCausticCloud or EldritchEyeShockExplosion or BloodDemonCorruptExplosion or 10801 or 10844 or 10857 or 12032 or 12033 or 10583 or 10584 or >= 7273 and <= 7279 => false,
        3347 => !g.Definition.Special,
        4336 => !g.Definition.Special,
        4337 => g.Definition.Special,
        5069 => !g.Definition.Special,
        10800 => g.CorpseEmpowered,
        10799 => !g.CorpseEmpowered && !g.Definition.Special,   // Scavenging casts a cascade only when empowered
        _ => true,
    };

    static bool GolemReady(GolemState.Golem g, GolemState.Ability a, double now)
    {
        if (!g.Charges.TryGetValue(a.Effect, out var charges)) return true;
        while (charges.TryPeek(out double at) && at <= now) charges.Dequeue();
        return charges.Count < a.Uses;
    }

    static void GolemStartCooldown(GolemState.Golem g, GolemState.Ability ability, double now)
    {
        if (ability.Cooldown <= 0) return;
        if (!g.Charges.TryGetValue(ability.Effect, out var charges)) g.Charges[ability.Effect] = charges = new();
        double readyAt = charges.TryPeek(out _) ? Math.Max(now, charges.Last()) : now;
        charges.Enqueue(readyAt + ability.Cooldown);
    }

    static bool ScavengingCorpse(SpawnedMonster corpse) => corpse.Hostile && !corpse.Ailments.Shattered
        && !IsSpectreCorpse(corpse) && IsCorpse(corpse);

    static void GolemReserveLocked(Player player, GolemState.Golem g, GolemState.Ability ability, uint target,
        SpawnedMonster? victim, (int X, int Y) aim, double now)
    {
        var m = g.Monster;
        if (g.Definition.Kind == "Spectre" && ability.Effect != SpectrePhaseRun)
            RemoveMinionStatBuffs(player, g, SpectrePhaseRunSource);
        bool attack = !ability.Attack.Spell && !ability.Attack.Secondary;
        DamageType? added = null;
        if (m.Effects[Stat.BaseConvertPctPhysicalDamageToRandomElement] > 0
            || attack && m.Effects[Stat.PhysicalDamagePctToAddAsRandomElement] > 0)
            added = (DamageType)(AreaRng(player).Next(3) + (int)DamageType.Lightning);
        int? weaponSeed = null;
        if (attack && g.Weapon?.LocalSources is { } local
            && (local.GetValueOrDefault(Stat.WeaponPhysicalDamagePctToAddAsRandomElement) > 0
                || local.GetValueOrDefault(Stat.LocalPhysicalDamagePctToConvertToARandomElement) > 0
                || local.GetValueOrDefault(Stat.LocalPhysicalDamagePctToGainAsColdOrLightning) > 0))
            weaponSeed = AreaRng(player).Next();
        var prismatic = DamageType.Fire;
        if (ability.Effect == ElementalHitCloneShot)
        {
            var last = g.LastPrismaticElement;
            int roll = AreaRng(player).Next(last is null ? 3 : 2) + (int)DamageType.Lightning;
            if (last is { } previous && roll >= (int)previous) roll++;
            prismatic = (DamageType)roll;
            g.LastPrismaticElement = prismatic;
        }
        if (added is not null || weaponSeed is not null || ability.Effect == ElementalHitCloneShot)
            ability = BuildGolemAbilities(player, m.Variety!, m.Level, g, g.Player, now, null, prismatic, added, weaponSeed)
                .FirstOrDefault(a => a.Effect == ability.Effect) ?? ability;
        ResetMinionStuck(g);
        int generation = ++m.ActionGeneration;
        ability = ReserveMinionChargeUse(g, ability);
        g.Pending = new(ability, target, victim, aim, now + ability.Attack.Seconds * ability.Contact, generation);
        m.BusyUntil = double.PositiveInfinity;
        player.Minions.OutputQueue.Add(new([], $"golem {g.Id:x} uses {ability.Id}", g.Id, m, PlayerMinions.OutputKind.GolemAction, Action: generation));
    }

    static byte[][]? GolemActionRecords(Player player, PlayerMinions.Output output,
        List<(GolemState.Golem Golem, PublishedMinionSkillSignature? Signature)>? pendingSkillSignatures = null)
    {
        if (output.TargetId is not uint id || OwnedFighter(player, id) is not { } g || !GolemCurrent(player, g)
            || g.Monster.Dead || g.Pending is not { Started: false } pending || pending.Generation != output.Action
            || pending.Generation != g.Monster.ActionGeneration) return null;
        double now = LockstepOrderStart(player, AreaTime(player));
        double rate = MonsterActionFactor(g.Monster, now);
        // A strike is reserved before the output gate. Another fighter may already have killed or
        // removed its victim. Never start a targeted action with a stale link or leave it reserved.
        bool staleTarget = pending.Victim is { } victim && pending.Ability.Effect is 406 or 9638
            && (victim.Dead || victim.Life == 0 || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(pending.Target), victim)
                || player.Area.Owned && player.Area.Delta.HasCreateFor(pending.Target, player));
        if (staleTarget || InGracePeriod(player) || !MinionPowered(player, g, now) || rate == 0 || !MinionEchoCurrent(player, g, pending))
        {
            g.Pending = null;
            g.Monster.BusyUntil = now;
            return null;
        }
        if (pending.RepeatIndex == 0 && Lifetap.Supported(g.Own) && !PayMinionLifetap(player, g, pending.Ability, now))
        {
            g.Pending = null;
            g.Monster.BusyUntil = now;
            return null;
        }
        var from = g.Monster.Walk.Position(now); var a = MinionSupportAction(player, g, pending);
        a = ApplyCloneMomentum(player, g, pending, a, now);
        g.Pending = pending = pending with { Ability = a };
        var clock = new ActionTimeClock(now, rate);
        double seconds = MonsterBuffedSkillSeconds(g.Monster, a.Attack, a.Attack.Seconds);
        if (a.Effect == SpectreBlight) seconds *= SpectreBlightPulses;
        bool beamChannel = a.Effect == EldritchEyeChannel;
        double duration = seconds * (beamChannel ? EldritchEyeActionSeconds : 1);
        var timing = new GolemActionClock(pending.Generation, clock, duration)
        {
            IsBlight = a.Effect == SpectreBlight,
            IsEldritchEyeChannel = beamChannel,
        };
        if (beamChannel)
        {
            timing.ChannelAim = pending.Aim;
            timing.ChannelSequence = NextMonsterMoveSequence(player, g.Monster);
        }
        GolemActionClocks.AddOrUpdate(g, timing);
        pending.Started = true;
        pending.At = clock.Deadline(duration * (beamChannel ? 1 : a.Contact));
        g.Monster.BusyUntil = clock.Deadline(duration);
        g.Monster.Walk.Order(from.X, from.Y, now);
        if (a.Effect is 349 or 2563 or 2574)
        {
            double speed = GolemWalkSpeed(g, now, rate);
            if (a.Effect is 2563 or 2574) speed *= 1 + GolemStat(a.Stats, Stat.CycloneMovementSpeedPlusPctFinal) / 100.0;
            g.Monster.Walk.SetSpeed(speed, now);
            g.Monster.Walk.Order(pending.Aim.X, pending.Aim.Y, now);
            if (GolemStat(a.Stats, Stat.CyclonePlacesGroundIce) != 0)
            {
                if (g.Own.GetValueOrDefault(Stat.SupportChillingAreasAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0)
                {
                    var stats = MergeSkillStats(g.Monster.Effects.Stats, a.Stats);
                    stats[Stat.SupportChillingAreasAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount] = 1;
                    timing.ChillStats = stats;
                }
                PlaceCycloneIceLocked(player, timing, from, now);
            }
        }
        if (SpectreShieldCharge(a.Effect))
        {
            int extra = Math.Max(0, GolemStat(a.Stats, Stat.ShieldChargeExtraDistance));
            double reach = Dist(from, pending.Aim);
            var direction = (ProjectileSession.Vector(pending.Aim) - ProjectileSession.Vector(from)).Unit;
            var end = ProjectileSession.Vector(from) + direction * Math.Min(MonsterSkills.ChargeDistance, reach + extra);
            var destination = ((int)Math.Round(end.X), (int)Math.Round(end.Y));
            if (!GolemDashPath(player, g.Monster, from, destination))
            {
                g.Pending = null;
                g.Monster.BusyUntil = now;
                GolemActionClocks.Remove(g);
                return null;
            }
            g.Pending = null;
            int bonus = GolemStat(a.Stats, MonsterSkills.ChargeStat);
            int nativeMovement = g.Monster.Mods.Effects.MovementPct;
            double speed = GolemWalkSpeed(g, now, rate) * Math.Max(.01, 1 + (nativeMovement + bonus) / 100d)
                / Math.Max(.01, 1 + nativeMovement / 100d);
            double starts = now + (player.Connection.LockstepClient ? MonsterSkills.ChargeStartDelay : 0);
            g.Monster.Walk.SetSpeed(speed, starts);
            g.Monster.Walk.Charge(destination.Item1, destination.Item2, MonsterSkills.ChargeDistance, starts);
            g.Monster.BusyUntil = Math.Max(starts, g.Monster.Walk.ArrivesAt) + player.LockstepActionTail;
            SetStats(player, g.Id, [(Stat.MovementVelocityPlusPct,
                MonsterClientMovementPct(g.Monster.Mods.Effects, nativeMovement + bonus))]);
            int AreaStat(uint key) => GolemStat(a.Stats, key) + g.Monster.Mods.Effects[key];
            timing.Charge = new(a, from, SkillArea.Modifier(AreaStat, spell: false));
            GolemStartCooldown(g, a, now);
            var chargeAction = InstanceProtocol.ActionStarted(id, from.X, from.Y, destination.Item1, destination.Item2,
                a.Skill,
                NextMonsterMoveSequence(player, g.Monster), player.MonsterOrderFlags);
            byte[]? priorChargeEnd = TakePendingFlinchTeardownLocked(player, g)?.Packet;
            if (!ShouldEmitMinionSkills(player, g, a, beam: null, out var pendingChargeSig, pendingSkillSignatures))
                return priorChargeEnd is null ? [chargeAction] : [priorChargeEnd, chargeAction];
            if (pendingChargeSig is not null)
            {
                if (pendingSkillSignatures is not null) pendingSkillSignatures.Add((g, pendingChargeSig));
                else PublishedMinionSkillSignatures.AddOrUpdate(g, pendingChargeSig);
            }
            var chargeSkills = InstanceEntities.PlayerSkillsChange(id, GolemNativeSkills(player, g.Monster.Level, [a]),
                []);
            return priorChargeEnd is null ? [chargeSkills, chargeAction] : [priorChargeEnd, chargeSkills, chargeAction];
        }
        if (pending.RepeatIndex == 0)
        {
            GolemStartCooldown(g, a, now);
            bool trap = a.Attack.Trap is not null || GolemStat(a.Stats, Stat.IsTrap) > 0
                || GolemStat(a.Stats, Stat.BaseSkillIsTrapped) > 0;
            if (AllyChargeUse(player, g.Monster, a.Effect, a.Attack.Spell, trap: trap) is { } use)
                ApplyMinionItemCharges(player, g, use, default, now, AreaRng(player));
        }
        if (a.Effect == SpectreSolarCannon && double.IsFinite(pending.At))
            ProjectilesFor(player).MarkSpectreSolarCannon(pending, pending.At - now);
        byte[]? priorActionEnd = TakePendingFlinchTeardownLocked(player, g)?.Packet;
        // The generic start for MoveDaemon deadlocks the 3.29.3d client. The moving wave
        // actor carries the presentation at contact, after the normal cast and cooldown.
        if (a.Effect == NavalTidalWave) return priorActionEnd is null ? [] : [priorActionEnd];
        // The skeleton dash needs movement presentation. A generic skill start can crash the 3.29.3d client.
        // Contact publishes the authoritative landing position after checking the path again.
        if (IsSkeletonDashEffect(a.Effect))
        {
            var dashAction = InstanceProtocol.ActionStarted(id, from.X, from.Y, pending.Aim.X, pending.Aim.Y,
                0x2909, NextMonsterMoveSequence(player, g.Monster), player.MonsterOrderFlags);
            return priorActionEnd is null ? [dashAction] : [priorActionEnd, dashAction];
        }
        var action = a.Effect is 9927 or 9928
            ? InstanceProtocol.InstantAction(id, a.Skill, pending.Aim.X, pending.Aim.Y)
            : InstanceProtocol.ActionStarted(id, from.X, from.Y, pending.Aim.X, pending.Aim.Y, a.Skill,
                beamChannel ? timing.ChannelSequence : (ushort)0xffff, player.MonsterOrderFlags,
                targetObjectId: beamChannel || pending.Target == 0 ? null : pending.Target);
        var presented = seconds == a.Attack.Seconds ? a : a with { Attack = a.Attack with { Seconds = seconds } };
        var beam = beamChannel ? g.Abilities.FirstOrDefault(skill => skill.Effect == EldritchEyeBeam) : null;
        if (!ShouldEmitMinionSkills(player, g, presented, beam, out var pendingSig, pendingSkillSignatures))
            return priorActionEnd is null ? [action] : [priorActionEnd, action];
        if (pendingSig is not null)
        {
            if (pendingSkillSignatures is not null) pendingSkillSignatures.Add((g, pendingSig));
            else PublishedMinionSkillSignatures.AddOrUpdate(g, pendingSig);
        }
        GolemState.Ability[] published = beam is not null ? [presented, beam] : [presented];
        var skillChange = InstanceEntities.PlayerSkillsChange(id, GolemNativeSkills(player, g.Monster.Level, published),
            []);
        return priorActionEnd is null ? [skillChange, action] : [priorActionEnd, skillChange, action];
    }

    static void UpdateGolemActionLocked(Player player, GolemState.Golem g, double now, double rate)
    {
        if (!GolemActionClocks.TryGetValue(g, out var timing)) return;
        var m = g.Monster;
        if (timing.Charge is { } charge)
        {
            if (m.ActionGeneration != timing.Generation || m.FlinchUntil > now)
            {
                var here = m.Walk.Position(now);
                m.Walk.Order(here.X, here.Y, now);
                EndSpectreShieldCharge(player, g, timing, now, rate);
                return;
            }
            var at = m.Walk.Position(now);
            var start = ProjectileSession.Vector(charge.Previous);
            var length = ProjectileSession.Vector(at) - start;
            double pathRadius = Math.Max(1, ShieldChargePathRadius * charge.Scale);
            double endRadius = Math.Max(pathRadius, ShieldChargeEndRadius * charge.Scale);
            bool arrived = now >= m.Walk.ArrivesAt;
            int maxMore = GolemStat(charge.Ability.Stats, Stat.ShieldChargeDamagePlusPctMaximum);
            double more = Math.Max(0, 1 + maxMore * Math.Min(1, Dist(charge.Start, at) / MonsterSkills.ChargeDistance) / 100d);
            int stunReduction = MonsterSkills.ChargeStunReduction(charge.Ability.Stats, charge.Start, at);
            foreach (var (id, target) in SnapshotMonstersNear(player.Area, at, length.Length + endRadius, now))
            {
                if (!target.Hostile || target.Dead || target.Invulnerable) continue;
                var position = target.Walk.Position(now);
                if (!MinionHasClearShot(player, at, position, LivingCollision.Size(target))) continue;
                var offset = ProjectileSession.Vector(position) - start;
                var near = offset - length.Unit * Math.Clamp(offset.Dot(length.Unit), 0, length.Length);
                if (length.Length > 0 && near.Length <= pathRadius + LivingCollision.Size(target) && charge.PathTargets.Add(id))
                    ResolveGolemHitLocked(player, g, charge.Ability, id, target, now, more, projectile: false,
                        stunThresholdReduction: stunReduction);
                if (arrived && Dist(at, position) <= endRadius + LivingCollision.Size(target))
                    ResolveGolemHitLocked(player, g, charge.Ability, id, target, now, more, projectile: false,
                        stunThresholdReduction: stunReduction);
            }
            charge.Previous = at;
            if (arrived) EndSpectreShieldCharge(player, g, timing, now, rate);
            return;
        }
        if (m.ActionGeneration == timing.Generation && timing.IsBlight)
        {
            if (m.FlinchUntil > now)
            {
                EvictGolemActionClockLocked(g, timing);
                return;
            }
            if (timing.Blight is { } blight)
            {
                double interval = timing.Duration / SpectreBlightPulses;
                while (timing.BlightPulse < SpectreBlightPulses
                    && timing.Clock.Deadline((timing.BlightPulse + 1) * interval) <= now)
                {
                    double at = timing.Clock.Deadline(++timing.BlightPulse * interval);
                    PulseSpectreBlight(player, g, blight, at);
                }
            }
            if (now >= m.BusyUntil && !timing.ActionEndedSent)
            {
                timing.ActionEndedSent = true;
                player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(g.Id), null, g.Id, m, WorldId: g.Id));
            }
        }
        if (timing.ChannelAim is { } aim)
        {
            if (m.ActionGeneration != timing.Generation || now < m.FlinchUntil)
                StopEldritchEyeChannelLocked(player, g, now);
            else
                TickEldritchEyeChannelLocked(player, g, timing, aim, now);
        }
        if (m.ActionGeneration != timing.Generation)
        {
            EvictGolemActionClockLocked(g, timing);
            return;
        }
        if (timing.ReaperStrikes is { } strikes)
            while (strikes.TryPeek(out var strike) && timing.Clock.Elapsed(now) >= strike.At
                && m.ActionGeneration == timing.Generation && !m.Dead)
            {
                strikes.Dequeue();
                strike.Hit(now);
            }
        if (now >= m.BusyUntil)
        {
            GolemActionClocks.Remove(g);
            // Lockstep needs the end of the guardian's Smite before it can play the next movement or attack.
            if (m.ActionGeneration == timing.Generation && now >= m.FlinchUntil && !timing.ActionEndedSent
                && !m.Dead && m.Life > 0 && g.Definition.Id == "AnimateGuardianAltX"
                && (player.Connection.LockstepClient || player.Frames.Players().Any(p => p.Connection.LockstepClient)))
            {
                timing.ActionEndedSent = true;
                player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(g.Id), GuardianSmiteEndedLog,
                    g.Id, m, WorldId: g.Id));
            }
            return;
        }
        if (timing.LastIcePatch is { } last)
        {
            var at = m.Walk.Position(now);
            if (Dist(last, at) >= CycloneIceRadius)
                PlaceCycloneIceLocked(player, timing, at, now);
        }
        if (rate == timing.Clock.Rate) return;
        timing.Clock.SetRate(now, rate);
        m.BusyUntil = timing.Clock.Deadline(timing.Duration);
        if (g.Pending is { Started: true, WarpArrival: false } pending && now < pending.At)
            pending.At = timing.Clock.Deadline(timing.Duration * (pending.Ability.Effect == EldritchEyeChannel
                ? 1 : pending.Ability.Contact));
    }

    static void EndSpectreShieldCharge(Player player, GolemState.Golem g, GolemActionClock timing, double now,
        double rate, bool forceEnd = false)
    {
        g.Monster.Walk.ChargesThrough = false;
        g.Monster.Walk.SetSpeed(GolemWalkSpeed(g, now, rate), now);
        SetStats(player, g.Id, [(Stat.MovementVelocityPlusPct,
            MonsterClientMovementPct(g.Monster.Mods.Effects, g.Monster.Mods.Effects.MovementPct))]);
        if (!timing.ActionEndedSent
            && (forceEnd || (timing.Generation == g.Monster.ActionGeneration && now >= g.Monster.FlinchUntil)))
        {
            timing.ActionEndedSent = true;
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(g.Id), null, g.Id, g.Monster, WorldId: g.Id));
        }
        EvictGolemActionClockLocked(g, timing);
    }

    static void PlaceCycloneIceLocked(Player player, GolemActionClock timing, (int X, int Y) at, double now)
    {
        timing.LastIcePatch = at;
        if (timing.ChillStats is { } stats)
            PlaceSkillChillingGroundLocked(player, at, CycloneIceRadius, 2.5, stats, proxy: true);
        else AddChilledGroundLocked(player, at, now + 2.5, CycloneIceRadius,
            "Metadata/Effects/Spells/ground_effects_v3/chilled/chilled_grd.ao", ally: true);
    }

    static double GolemWalkSpeed(GolemState.Golem minion, double now, double rate)
    {
        var m = minion.Monster;
        int shieldMove = minion.MaximumShield > 0 && minion.ShieldPool.Full
            ? m.Effects[Stat.MovementVelocityPlusPctOnFullEnergyShield] : 0;
        int bleedMove = m.Bleeds.BurningAt(now) ? m.Effects[Stat.MovementSpeedPlusPctWhileBleeding] : 0;
        var (factor, _) = MonsterWalkModifiers(m, now, (int)Math.Round(100 * (rate - 1)),
            ToxicWalkFactor(m), BearTrapWalkFactor(m, now), EnsnaredWalkFactor(m, now), extraMovementPct: shieldMove + bleedMove);
        m.Ailments.WalkFactor = factor;
        double skillSpeed = Math.Max(0, 1 + GolemStat(minion.Own, Stat.ActiveSkillMinionMovementVelocityPlusPctFinal) / 100d);
        double speed = m.Effects.UncappedMovementSpeed(m.Variety!.MovementSpeed) * MonsterSpeedRoll.Factor(m.SpeedRoll)
            * Math.Max(.01, factor) * skillSpeed;
        // Client monster.ot gives monsters base movement_velocity_cap = 128; Raise Spectre adds -53 (cap 75).
        // GolemModifiers already folds golem.Own[Stat.MovementVelocityCap] into m.Effects.
        return m.Effects.MovementVelocityCap is > 0 and var cap ? Math.Min(speed, cap) : speed;
    }

    static int SkitterReach(bool defensive) => defensive ? DefensiveMinionMaximumRange : 100;

    // A Skitterbot's own reach for seeking a placed object: the defensive stance caps it at
    // DefensiveMinionMaximumRange of the player, otherwise 100. Shared by the reservation-bot scan
    // (ReservationMinions.PendingSkitterPlaced) and the placed-skill trigger (PlacedSkills).
    static int SkitterBotReach(GolemState.Golem g, double now) =>
        SkitterReach(!HearsWhispers(g, now)
            && MinionStance(g.Own, g.Player, g.Definition.IsGolem,
                MinionBlockRecent(g.BlockedAt, now)).Defensive);

    // Skitterbots actively seek nearby enemies so their Chilling and Shocking auras reach monsters instead of orbiting
    // the player. Armed traps/mines take priority before enemy-seeking can set NextMove. Prefer enemies not yet
    // affected by this bot's ailment, falling back to the nearest enemy in leash range, and approach an adjacent clear
    // cell rather than the enemy's own solid body. With the defensive stance (Meat Shield, unless also aggressive)
    // enemies, traps and mines are sought only within DefensiveMinionMaximumRange of the player; otherwise 100.
    static void SkitterStepLocked(Player player, GolemState.Golem g, (int X, int Y) here, (int X, int Y) owner,
        double now, bool defensive)
    {
        int reach = SkitterReach(defensive);
        if (PendingSkitterPlaced(player, g, owner, now, reach) is { } pending)
        {
            if (now >= g.NextMove && Dist(here, pending.At) > 8 && SkitterApproachCell(player, g, pending.At) is { } goal)
                GolemMoveLocked(player, g, goal, now);
            return;
        }
        int auraRadius = SkitterAuraRadius(player, g, now);
        bool bestUncovered = false;
        double bestDist = double.MaxValue;
        (int X, int Y) bestAt = default;
        SpawnedMonster? best = null;
        foreach (var (id, monster) in player.Area.MonstersNear(owner, reach, now))
        {
            if (!MinionMayTarget(monster)) continue;
            var at = monster.Walk.Position(now);
            if (Dist(at, owner) > reach) continue;
            bool uncovered = !SkitterAuraCovers(g, monster, now);
            double dist = Dist(at, here);
            if (best is null || (uncovered && !bestUncovered) || (uncovered == bestUncovered && dist < bestDist))
            {
                best = monster;
                bestUncovered = uncovered;
                bestDist = dist;
                bestAt = at;
            }
        }
        if (best is null) { GolemFollowLocked(player, g, owner, now); return; }
        if (bestDist <= Math.Max(6, auraRadius * 0.5) || now < g.NextMove) return;
        int size = Math.Max(0, LivingCollision.Size(g.Monster));
        int offset = Math.Max(2, Math.Max(0, LivingCollision.Size(best)) + size + 1);
        GolemMoveLocked(player, g, SkitterApproachCell(player, g.Id, here, bestAt, size, offset), now);
    }

    static (int X, int Y) SkitterApproachCell(Player player, uint selfId, (int X, int Y) here, (int X, int Y) target, int size, int offset)
    {
        bool Floor(int x, int y) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y));
        var blockers = player.MonsterBlockers(selfId);
        int w = player.Layout.GridW > 0 ? player.Layout.GridW : int.MaxValue;
        int h = player.Layout.GridH > 0 ? player.Layout.GridH : int.MaxValue;
        ReadOnlySpan<(int Dx, int Dy)> dirs =
            [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];
        double baseAngle = Math.Atan2(here.Y - target.Y, here.X - target.X);
        int start = ((int)Math.Round(baseAngle / (Math.PI / 4)) % 8 + 8) % 8;
        (int X, int Y)? walkableFallback = null;
        for (int i = 0; i < 8; i++)
        {
            int idx = (start + (i % 2 == 1 ? (i + 1) / 2 : -i / 2) + 8) % 8;
            int cx = target.X + dirs[idx].Dx * offset;
            int cy = target.Y + dirs[idx].Dy * offset;
            if (!Floor(cx, cy)) continue;
            walkableFallback ??= (cx, cy);
            if (CollisionEscape.Clear((cx, cy), w, h, Floor, blockers, moverSize: size))
                return (cx, cy);
        }
        return walkableFallback ?? target;
    }

    internal static bool MinionHasClearShot(Player player, (int X, int Y) from, (int X, int Y) to, int targetRadius)
    {
        if (from == to) return true;
        double dx = to.X - from.X, dy = to.Y - from.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist <= targetRadius) return true;
        double endX = targetRadius > 0 ? to.X - dx / dist * targetRadius : to.X;
        double endY = targetRadius > 0 ? to.Y - dy / dist * targetRadius : to.Y;
        var start = new ProjectileVector(from.X, from.Y);
        var end = new ProjectileVector(endX, endY);
        if (ProjectileGrid.Of(player.Layout.Id, player.Seed) is { } grid)
            return ProjectileGeometry.TraceGrid(start, end, (x, y) => (x != to.X || y != to.Y) && grid.Blocks(x, y)) is null;
        if (player.Layout.Sight is { } sight)
            return ProjectileGeometry.TraceGrid(start, end, (x, y) => (x != to.X || y != to.Y) && sight(x, y) == 0) is null;
        return true;
    }

    static void ResetMinionStuck(GolemState.Golem g)
    {
        if (!GolemStuck.TryGetValue(g, out var stuck)) return;
        stuck.StuckSince = double.NaN;
        stuck.LastCheck = double.NegativeInfinity;
    }

    static void CheckMinionStuckLocked(Player player, GolemState.Golem g, (int X, int Y) here, bool shouldMove, double now)
    {
        var stuck = GolemStuck.GetOrCreateValue(g);
        const double delay = 0.75;
        bool interrupted = now < stuck.LastCheck || now - stuck.LastCheck > delay;
        stuck.LastCheck = now;
        var walk = g.Monster.Walk;
        if (!shouldMove || walk.MovementBlocked(now) || interrupted || Dist(here, stuck.LastProgressPos) >= 2)
        {
            stuck.LastProgressPos = here;
            stuck.StuckSince = double.NaN;
            return;
        }
        // Each retry can start a path whose first step a body then blocks. Give the step
        // a chance to land, but keep the stall time until the follower actually makes progress.
        if (walk.Moving(now) && walk.Destination != here) return;
        if (double.IsNaN(stuck.StuckSince)) stuck.StuckSince = now;
        if (now - stuck.StuckSince < delay) return;
        int size = Math.Max(0, LivingCollision.Size(g.Monster));
        FlushPendingFlinchTeardownLocked(player, g);
        var at = NextToPlayer(player, size, g.Id);
        g.Monster.Walk = NewOwnedMinionWalk(player, g, at, walk.Speed);
        g.Monster.ActionGeneration++; g.Monster.LastTarget = null;
        stuck.LastProgressPos = at;
        stuck.StuckSince = double.NaN;
        player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(g.Id, g.Monster, at, "golem unstuck teleport"));
    }

    static (int X, int Y) MinionFollowSlot(Player player, GolemState.Golem g, (int X, int Y) owner, int size)
    {
        uint ordinal = g.Id;
        int ring = Math.Max(4, size + LivingCollision.PlayerSize + 2) + (int)((ordinal / 8) % 3) * 3;
        double baseAngle = ((ordinal % 8) + ((ordinal / 8) % 3) * 0.5) * (Math.PI / 4);
        for (int i = 0; i < 8; i++)
        {
            double angle = baseAngle + i * (Math.PI / 4);
            var cell = (owner.X + (int)Math.Round(Math.Cos(angle) * ring),
                owner.Y + (int)Math.Round(Math.Sin(angle) * ring));
            if (player.Layout.WalkableFor(cell.Item1, cell.Item2, size) && !player.Barrier.Contains(cell))
                return cell;
        }
        return NextToPlayer(player, size, g.Id);
    }

    static void GolemFollowLocked(Player player, GolemState.Golem g, (int X, int Y) owner, double now)
    {
        var m = g.Monster;
        int size = Math.Max(0, LivingCollision.Size(m));
        var here = m.Walk.Position(now);
        double distance = Dist(here, owner);
        if (distance > 18)
        {
            if (now >= g.NextMove) GolemMoveLocked(player, g, MinionFollowSlot(player, g, owner, size), now,
                fallbackToOwner: owner);
            CheckMinionStuckLocked(player, g, here, true, now);
        }
        else
        {
            if (GolemStuck.TryGetValue(g, out var stuck))
            {
                stuck.StuckSince = double.NaN;
                stuck.LastProgressPos = here;
                stuck.LastCheck = now;
            }
            var wander = GolemWander.GetOrCreateValue(g);
            if (now >= wander.Next && now >= g.NextMove && now >= m.Walk.ArrivesAt)
            {
                int start = (int)((g.Id + (uint)(now / 4)) % 8);
                int radius = Math.Max(9, size + LivingCollision.PlayerSize + 2);
                for (int i = 0; i < 8; i++)
                {
                    double angle = ((start + i) % 8) * Math.PI / 4;
                    var dest = (owner.X + (int)Math.Round(Math.Cos(angle) * radius),
                        owner.Y + (int)Math.Round(Math.Sin(angle) * radius));
                    if (!player.Layout.WalkableFor(dest.Item1, dest.Item2, size) || player.Barrier.Contains(dest)) continue;
                    if (player.Connection.LockstepClient && !LockstepTakesMove(here, dest)) continue;
                    GolemMoveLocked(player, g, dest, now);
                    wander.Next = now + 3 + g.Id % 3;
                    return;
                }
                wander.Next = now + 1;
            }
        }
    }

    static void GolemMoveLocked(Player player, GolemState.Golem g, (int X, int Y) to, double now, (int X, int Y)? fallbackToOwner = null)
    {
        if (now < g.NextMove || g.Monster.LastTarget is { } old && Dist(old, to) < 5 && now < g.Monster.Walk.ArrivesAt) return;
        int size = Math.Max(0, LivingCollision.Size(g.Monster));
        bool CanStand((int X, int Y) cell) => !player.Barrier.Contains(cell)
            && (g.Definition.Kind == "RagingSpirit" ? g.Monster.Walk.Floor(cell.X, cell.Y)
                : player.Layout.WalkableFor(cell.X, cell.Y, size));
        if (!CanStand(to))
        {
            var nearTo = player.Layout.Near(to);
            if (CanStand(nearTo)) to = nearTo;
            else if (fallbackToOwner is { } fb && CanStand(fb)) to = fb;
            else return;
        }
        var m = g.Monster; var from = m.Walk.Position(now);
        if (player.Connection.LockstepClient)
        {
            if (!LockstepTakesMove(from, to)) return;
            if (InAreaFrame(player))
            {
                if (!HasMinionMoveBudget(player)) return;
                FlushPendingFlinchTeardownLocked(player, g);
                g.NextMove = now + .5;
                int generation = ++m.ActionGeneration;
                player.Minions.OutputQueue.Add(new([], null, g.Id, m, Action: generation, At: to, WorldId: g.Id));
                return;
            }
        }
        if (!HasMinionMoveBudget(player)) return;
        var saved = m.Walk.Save();
        m.Walk.Order(to.X, to.Y, now);
        if (m.Walk.Destination == from && to != from && fallbackToOwner is { } owner && owner != to && CanStand(owner))
        {
            m.Walk.Order(owner.X, owner.Y, now);
            to = owner;
        }
        if (m.Walk.Destination == from)
        {
            m.Walk.Restore(saved);
            g.NextMove = now + .5;
            if (!player.Connection.LockstepClient && m.LastTarget is not null)
                player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(g.Id), null, g.Id, m,
                    Action: ++m.ActionGeneration, WorldId: g.Id));
            m.LastTarget = null;
            return;
        }
        var aim = CutToLeg(m, to, now, saved);
        if (player.Connection.LockstepClient && !LockstepTakesMove(from, aim))
        {
            m.Walk.Restore(saved);
            m.Leg = null;
            return;
        }
        ConsumeMinionMoveBudget(player);
        FlushPendingFlinchTeardownLocked(player, g);
        // A cut leg (LegCells / speed) can end before the half-second clock; do not make the minion
        // stand until then. Otherwise now + .5 stays.
        g.NextMove = m.Leg is null || !double.IsFinite(m.Walk.ArrivesAt)
            ? now + .5 : Math.Min(now + .5, m.Walk.ArrivesAt);
        m.LastTarget = to; int gen = ++m.ActionGeneration;
        player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStarted(g.Id, from.X, from.Y, aim.X, aim.Y,
            0x2909, NextMonsterMoveSequence(player, m), player.MonsterOrderFlags), null, g.Id, m, Action: gen, WorldId: g.Id));
    }

    public static byte[]? GolemMoveAtGate(Player player, uint id, SpawnedMonster m, (int X, int Y) to) =>
        GolemMoveAtGate(player, id, m, to, expectedGeneration: 0);

    internal static byte[]? GolemMoveAtGate(Player player, uint id, SpawnedMonster m, (int X, int Y) to,
        int expectedGeneration)
    {
        if (m.Dead || m.Life == 0 || MonsterAsleep(player, id)) return null;
        double at;
        if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame)
        {
            StepWalkers(player, frame.Start);
            at = frame.Start;
        }
        else at = AreaTime(player);
        if (m.Hostile && (MonsterImmobile(m) || !MonsterSummonMayAct(player, m, at))) return null;
        var from = m.Walk.Position(at);
        if (player.Connection.LockstepClient && !LockstepTakesMove(from, to)) return null;
        if (player.Connection.LockstepClient && !HasMinionMoveBudget(player))
        {
            // Let a budget-deferred move retry on the next frame unless a newer move already superseded it.
            if (OwnedFighter(player, id) is { } deferred
                && (expectedGeneration == 0 || m.ActionGeneration == expectedGeneration))
                deferred.NextMove = 0;
            return null;
        }
        var saved = m.Walk.Save();
        var start = m.Walk.Order(to.X, to.Y, at);
        if (m.Walk.Destination == from)
        {
            m.Walk.Restore(saved);
            m.NextChaseRetryAt = at + MonsterAiCadence.RetrySeconds;
            return null;
        }
        var aim = CutToLeg(m, to, at, saved);
        if (player.Connection.LockstepClient && !LockstepTakesMove(from, aim))
        {
            m.Walk.Restore(saved);
            m.Leg = null;
            m.NextChaseRetryAt = at + MonsterAiCadence.RetrySeconds;
            return null;
        }
        // The same cut-leg stand: clamp NextMove to the leg's arrival, but never move a NextMove a
        // newer order set (generation guard binds only when expectedGeneration is not 0).
        if (m.Leg is not null && double.IsFinite(m.Walk.ArrivesAt) && OwnedFighter(player, id) is { } fighter
            && (expectedGeneration == 0 || m.ActionGeneration == expectedGeneration))
            fighter.NextMove = Math.Min(fighter.NextMove, m.Walk.ArrivesAt);
        if (player.Connection.LockstepClient) ConsumeMinionMoveBudget(player);
        m.ClientChase = null;
        m.ClientActionWalkStop = null;
        m.LastTarget = to;
        return InstanceProtocol.ActionStarted(id, start.X, start.Y, aim.X, aim.Y,
            0x2909, NextMonsterMoveSequence(player, m), player.MonsterOrderFlags);
    }

    static void QueueReaperStrike(Player player, GolemState.Golem g, GolemState.Action action, int effect,
        (int X, int Y) centre, double remainingFraction, Func<(int X, int Y), int, bool> covers)
    {
        if (!GolemActionClocks.TryGetValue(g, out var timing) || timing.Generation != action.Generation) return;
        double progress = action.Ability.Contact + (1 - action.Ability.Contact) * remainingFraction;
        (timing.ReaperStrikes ??= new()).Enqueue((timing.Duration * progress,
            contact => ReaperStrikeLocked(player, g, effect, centre, contact, covers)));
    }

    static void ReaperStrikeLocked(Player player, GolemState.Golem g, int effect, (int X, int Y) centre,
        double now, Func<(int X, int Y), int, bool> covers, double maxRadius = 40)
    {
        if (g.Abilities.FirstOrDefault(a => a.Effect == effect) is not { } strike) return;
        // The longest stationary strike is a 39 by 7 half-strip. The dash supplies its actual length.
        foreach (var (id, target) in player.Area.MonstersNear(centre, maxRadius))
        {
            if (!target.Hostile || target.Dead || target.Life == 0) continue;
            var at = target.Walk.Position(now);
            int size = LivingCollision.Size(target);
            if (covers(at, size) && MinionHasClearShot(player, centre, at, size))
                GolemHitLocked(player, g, strike, id, target, now);
        }
    }

    public static void GolemAbilityContactLocked(Player player,
        GolemState.Golem g, GolemState.Action action, double now)
    {
        if (InGracePeriod(player) || !MinionPowered(player, g, now)) return;
        if (action.Ability.Effect == SpectreLightningWarp)
        {
            SpectreWarpLocked(player, g, action, now);
            return;
        }
        // The spectre role fallback consumes utility skills without a spell branch.
        if (action.Ability.Effect == SpectreEmpoweringHowl && g.Definition.Kind == "Spectre")
        {
            int Own(uint key) => GolemStat(action.Ability.Stats, key);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => g.Monster.Effects[key], Own);
            int fire = Own(Stat.EmpoweringCryPhysicalDamageAddedAsFireDamagePct);
            if (fire > 0 && seconds > 0)
                ApplySpectreAllyBuffLocked(player, g, SpectreEmpoweringHowlSource, BuffRows.Find("empowering_howl"),
                    new Dictionary<uint, int> { [Stat.PhysicalDamagePctToAddAsFire] = fire }, [(uint)fire], seconds, now);
            return;
        }
        if (g.Definition.Kind == "Spectre")
        {
            if (ReleaseSpectreRoleLocked(player, g, action, now)) return;
            if (action.Ability.Effect != SpectreSpiderMortar)
                QueueSpectreChildrenLocked(player, g, action.Ability.Effect, action.Aim);
        }
        if (SpectreChargeRoar(g, action.Ability.Effect) is { } charge)
        {
            ReleaseSpectreChargeRoarLocked(player, g, g.Monster.Walk.Position(now), charge, action.Ability, now);
            return;
        }
        var a = action.Ability; var at = g.Monster.Walk.Position(now);
        if (a.Effect == SpectreIceShield && g.Definition.Kind == "Spectre")
        {
            int Own(uint key) => GolemStat(a.Stats, key);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => g.Monster.Effects[key], Own);
            ushort row = BuffRows.Find("new_arctic_armour");
            System.Diagnostics.Debug.Assert(row != 0 && Own(Stat.ChillEnemyWhenHitDurationMs) == 500);
            if (row != 0)
                AddMinionStatBuff(player, g, SpectreIceShieldSource, row, g.Id, new Dictionary<uint, int>
                {
                    [Stat.ChillEnemyWhenHitDurationMs] = Own(Stat.ChillEnemyWhenHitDurationMs),
                }, seconds);
            return;
        }
        if (ReleaseAscendedSentinelAttack(player, g, action, at, now)) return;
        if (g.Definition.Kind == ItemHarbingerFamily)
        {
            ReleaseItemHarbingerSkillLocked(player, g, action, now);
            return;
        }
        if (g.Definition.Kind == LivingLightningFamily && a.Effect == LivingLightningZapEffect)
        {
            ReleaseLivingLightningZapLocked(player, g, action, now);
            return;
        }
        if (IsSkeletonDashEffect(a.Effect))
        {
            if (GolemDashPath(player, g.Monster, at, action.Aim))
            {
                var end = action.Aim;
                g.Monster.Walk = player.NewMonsterWalk(g.Id, end.X, end.Y, g.Monster.Walk.Speed, LivingCollision.Size(g.Monster), false);
                player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(g.Id, g.Monster, end));
            }
            return;
        }
        if (a.Effect == 10583 && g.Definition.Kind == "Reaper")
        {
            if (!GolemDashPath(player, g.Monster, at, action.Aim)) return;
            var end = action.Aim;
            var facing = GroundSlamWave.Direction(at, end);
            double length = Dist(at, end);
            bool Path((int X, int Y) target, int size)
            {
                double dx = target.X - at.X, dy = target.Y - at.Y;
                double along = Math.Clamp(dx * facing.X + dy * facing.Y, 0, length);
                double x = dx - along * facing.X, y = dy - along * facing.Y;
                double radius = 10.5 + size;
                return x * x + y * y <= radius * radius;
            }
            ReaperStrikeLocked(player, g, 7279, at, now, Path, length + 10.5);
            g.Monster.Walk = player.NewMonsterWalk(g.Id, end.X, end.Y, g.Monster.Walk.Speed, LivingCollision.Size(g.Monster), false);
            player.Minions.OutputQueue.Add(new(InstanceProtocol.Teleport(g.Id, end.X, end.Y), null, g.Id, g.Monster, WorldId: g.Id));
            QueueReaperStrike(player, g, action, 7278, end, .33,
                (target, size) => GroundSlamWave.Covers(facing, end, target, 90, 24 + size));
            return;
        }
        if (a.Effect == 8231 && g.Definition.Kind == "Reaper")
        {
            var facing = GroundSlamWave.Direction(at, action.Aim);
            if (facing == default) facing = (1, 0);
            bool Side((int X, int Y) target, int size, double rotation)
            {
                double forwardX = facing.X * Math.Cos(rotation) - facing.Y * Math.Sin(rotation);
                double forwardY = facing.X * Math.Sin(rotation) + facing.Y * Math.Cos(rotation);
                double dx = target.X - at.X, dy = target.Y - at.Y;
                double along = dx * forwardX + dy * forwardY;
                return along >= -size && along <= 39 + size
                    && Math.Abs(dx * forwardY - dy * forwardX) <= 7 + size;
            }
            ReaperStrikeLocked(player, g, 7275, at, now, (target, size) => Dist(target, at) <= 18 + size);
            QueueReaperStrike(player, g, action, 7276, at, .33, (target, size) => Side(target, size, Math.PI / 6));
            QueueReaperStrike(player, g, action, 7277, at, .67, (target, size) => Side(target, size, -Math.PI / 6));
            return;
        }
        if (a.Effect == 10584)
        {
            var direction = GroundSlamWave.Direction(at, action.Aim);
            if (player.Layout.WalkableFor(action.Aim.X, action.Aim.Y, LivingCollision.Size(g.Monster)))
            {
                at = action.Aim;
                g.Monster.Walk = player.NewMonsterWalk(g.Id, action.Aim.X, action.Aim.Y, g.Monster.Walk.Speed, LivingCollision.Size(g.Monster), false);
                player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(g.Id, g.Monster, action.Aim));
            }
            bool Covers((int X, int Y) target, int size) => GroundSlamWave.Covers(direction, at, target, 90, 28 + size);
            ReaperStrikeLocked(player, g, 7273, at, now, Covers);
            QueueReaperStrike(player, g, action, 7274, at, .5, Covers);
            return;
        }
        if (a.Effect is 12032 or 12033) { ReaperConsumedLocked(player, g, action, now); return; }
        if (a.Effect == 9638)
        {
            AnimatedGuardianSmiteLocked(player, g, action, now);
            return;
        }
        if (a.Effect is 9927 or 9928) HolyRelicRegenerationLocked(player, g, a, now);
        if (ActivateSpectrePrideLocked(player, g, a, now)) return;
        if (ActivateSpectreOverchargeLocked(player, g, a, now)) return;
        if (ActivateSpectreUtilityBuffLocked(player, g, a, now)) return;
        if (ActivateNativeMinionAuraLocked(player, g, a, now)) return;
        if (a.Effect == 10801)
        {
            if (action.Victim is { } corpse && ReferenceEquals(corpse, player.Area.Monsters.GetValueOrDefault(action.Target))
                && ScavengingCorpse(corpse) && Dist(at, corpse.Walk.Position(now)) <= 15)
            {
                corpse.CorpseConsumed = true;
                corpse.Ignites.RetireCorpse();
                g.CorpseEmpowered = true;
                g.Monster.Life = (uint)Math.Min(g.Monster.MaxLife, (long)g.Monster.Life + g.Monster.MaxLife / 5);
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(action.Target), "golem consumed corpse",
                    WorldId: action.Target, RemovesObject: true));
                player.Minions.OutputQueue.Add(new([], "golem recovers from consumed corpse", g.Id, g.Monster, PlayerMinions.OutputKind.Life));
            }
            return;
        }
        if (a.Effect is 4336 or 4337)
        {
            double duration = SkillDurationModifiers.Seconds(GolemStat(a.Stats, Stat.BaseSkillEffectDuration),
                _ => 0, key => GolemStat(a.Stats, key) + GolemStat(g.Own, key), DurationKinds(player, a.Effect));
            if (duration <= 0) return;
            var (dps, unitDps, normalIncrease) = GolemHazardDamage(player, g, now,
                GolemStat(a.Stats, Stat.BaseChaosDamageToDealPerMinute) / 60.0, area: true, DamageType.Chaos);
            (dps, unitDps) = (dps * DoedreSewers.MinionDamageFactor(player), unitDps * DoedreSewers.MinionDamageFactor(player));
            g.Hazards.Add(new(a.Effect, at, now + duration, a.Radius,
                dps, DamageType.Chaos, Follows: true, Wither: a.Effect == 4337,
                UnitDamagePerSecond: unitDps, NormalDamageIncrease: normalIncrease) { LastAt = now });
            return;
        }
        if (a.Effect == 5908)
        {
            double duration = SkillDurationModifiers.Seconds(GolemStat(a.Stats, Stat.BaseSkillEffectDuration),
                _ => 0, key => GolemStat(a.Stats, key) + GolemStat(g.Own, key), DurationKinds(player, a.Effect));
            if (duration <= 0) return;
            uint obj = player.TakeObjectId();
            var orb = new EffectObject(action.Aim.X, action.Aim.Y, "Metadata/Effects/Spells/monsters_effects/lightning_elemental/orb/orb.ao");
            player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(obj, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), orb.Blob()), "lightning golem orb", WorldId: obj, CreatesObject: true));
            player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(obj), null, WorldId: obj));
            var discharge = new GolemState.Hazard(a.Effect, action.Aim, now + duration, 40, 0, DamageType.Lightning) { LastAt = now, Object = obj };
            if (a.RepeatCriticalRoll.HasValue) LightningOrbEchoes.Add(discharge, a);
            g.Hazards.Add(discharge);
            return;
        }
        if (g.Definition.Kind == "Spectre" && a.Effect == 1463
            && MonsterStormOf(SkillsFor(player), a.Effect, g.Monster.Level) is { } storm)
        {
            double scale = a.Radius / Math.Max(1, GolemStat(a.Stats, Stat.ActiveSkillBaseAreaOfEffectRadius));
            var scaled = storm with { Radius = storm.Radius * scale };
            var fall = a with { Radius = storm.ImpactRadius * scale };
            System.Diagnostics.Debug.Assert(fall.Radius > 0 && storm.DelayMs > 0);
            foreach (var (when, cell) in StormFalls(scaled, now, action.Aim, g.Id, (ushort)action.Generation))
                g.Pulses.Add(new(fall, cell, when, 1, Once: true) { Next = when });
            return;
        }
        if (a.Effect is 3229 or 3239 && g.Definition.Kind == "Spectre")
        {
            var direction = (ProjectileSession.Vector(action.Aim) - ProjectileSession.Vector(at)).Unit;
            var stats = MergeSkillStats(g.Monster.Effects.Stats, a.Stats);
            int reach = SkillArea.Radius(30 + GolemStat(a.Stats, Stat.ActiveSkillBaseAreaLengthPlus),
                stats.GetValueOrDefault, spell: true);
            foreach (var (id, target) in SnapshotMonstersNear(player.Area, at, reach, now))
                if (GroundSlamWave.Covers((direction.X, direction.Y), at, target.Walk.Position(now), 25, reach))
                    GolemHitLocked(player, g, a, id, target, now);
            return;
        }
        if (SpectreIncaLaser(a.Effect))
        {
            var origin = ProjectileSession.Vector(at);
            var direction = (ProjectileSession.Vector(action.Aim) - origin).Unit;
            foreach (var (id, target) in SnapshotMonstersNear(player.Area, at, a.Attack.Range, now))
            {
                var offset = ProjectileSession.Vector(target.Walk.Position(now)) - origin;
                var closest = direction * Math.Clamp(offset.Dot(direction), 0, a.Attack.Range);
                if ((offset - closest).Length <= 3 + LivingCollision.Size(target))
                    GolemHitLocked(player, g, a, id, target, now);
            }
            return;
        }
        if (a.Effect == NeedleHorrorRainOfSpines)
        {
            // spinerain.ao: impact particles play 197 ms into the falling effect.
            double landAt = now + .197;
            g.Pulses.Add(new(a, action.Aim, landAt, 1, Once: true) { Next = landAt });
            return;
        }
        if (a.Effect == 9511)
        {
            int count = Math.Clamp(1 + GolemStat(a.Stats, Stat.NumberOfAdditionalArrows)
                + GolemStat(g.Own, Stat.NumberOfAdditionalArrows) + GolemStat(g.Own, Stat.NumberOfAdditionalProjectiles)
                + GolemStat(g.Gear, Stat.NumberOfAdditionalArrows), 1, 256);
            double spread = 24 * a.Radius / 10;
            var enemyList = new List<ProjectileVector>();
            foreach (var (_, monster) in player.Area.MonstersNear(action.Aim, spread + 2, now))
                if (monster.Hostile && !monster.Dead && monster.Life > 0 && !monster.NonTargetable)
                    enemyList.Add(ProjectileSession.Vector(monster.Walk.Position(now)));
            var landings = RainLandings("RainOfArrows", ProjectileSession.Vector(action.Aim), count, spread, enemyList, AreaRng(player));
            for (int i = 0; i < landings.Count; i++)
            {
                var p = landings[i]; double when = now + .35 + i * .04;
                g.Pulses.Add(new(a, ((int)Math.Round(p.X), (int)Math.Round(p.Y)), when, 1, Once: true) { Next = when });
            }
            return;
        }
        if (a.Effect == 1074)
        {
            double outer = a.Radius * ShockNovaRingOuter / ShockNovaRadius;
            double inner = a.Radius * ShockNovaRingInner / ShockNovaRadius;
            System.Diagnostics.Debug.Assert(inner <= outer && outer <= a.Radius);
            double ringMore = Math.Max(0, 1 + GolemStat(a.Stats, Stat.NewshocknovaFirstRingDamagePlusPctFinal) / 100d);
            foreach (var (id, target) in SnapshotMonstersNear(player.Area, at, outer, now))
            {
                int size = LivingCollision.Size(target);
                double distance = Dist(target.Walk.Position(now), at);
                if (distance - size <= outer && distance + size >= inner)
                    ResolveGolemHitLocked(player, g, a, id, target, now, ringMore, projectile: false);
            }
            double due = now + ShockNovaOuterDelay;
            g.Pulses.Add(new(a, at, due, 1, Once: true) { Next = due });
            return;
        }
        if (a.Projectile is not null)
        {
            // Skeleton Mages' bolts leave for where the victim stands at release, not where it stood at booking. A
            // victim that has gone beyond the cast range (a far teleport) keeps the booked aim, so the bolt's range is
            // not stretched after it.
            var aim = action.Aim;
            if (a.Effect is 886 or 893 or 899 && action.Victim is { } victim
                && ReferenceEquals(victim, player.Area.Monsters.GetValueOrDefault(action.Target))
                && ValidMinionCombatTarget(player, victim)
                && victim.Walk.Position(now) is var stands
                && Dist(g.Monster.Walk.Position(now), stands) <= a.Attack.Range + LivingCollision.Size(victim))
                aim = stands;
            GolemLaunch(player, g, a, aim, now, nova: a.Effect == 5026);
            return;
        }
        if (a.Effect is 3347 or 10799 or 10800
            || g.Definition.Kind == "Spectre" && SkillCatalog.ActionTypeId(a.Effect) == "Upheaval"
                && GolemStat(a.Stats, Stat.UpheavalNumberOfSpikes) > 0)
        {
            double dx = action.Aim.X - at.X, dy = action.Aim.Y - at.Y, length = Math.Max(1, Dist(at, action.Aim));
            int spikes = Math.Clamp(GolemStat(a.Stats, Stat.UpheavalNumberOfSpikes), 1, 12);
            for (int i = 0; i < spikes; i++)
            {
                var spikeAt = (at.X + (int)Math.Round(dx / length * (8 + i * 10)), at.Y + (int)Math.Round(dy / length * (8 + i * 10)));
                double when = now + i * .1;
                g.Pulses.Add(new(a, spikeAt, when, 1) { Next = when });
            }
            if (a.Effect == 10800) g.CorpseEmpowered = false;
            GolemPulsesLocked(player, g, now); return;
        }
        if (a.Effect is 2563 or 2574 or 349)
        {
            bool cyclone = a.Effect is 2563 or 2574;
            double duration = cyclone ? GolemStat(a.Stats, Stat.BaseSkillEffectDuration) / 1000.0 : Math.Max(.1, g.Monster.BusyUntil - now);
            int hits = 1 + Math.Max(0, GolemStat(a.Stats, Stat.BaseSkillNumberOfAdditionalHits));
            double interval = cyclone ? Math.Max(.1, a.Attack.Seconds / hits) : .1;
            g.Monster.BusyUntil = now + duration;
            g.Pulses.Add(new(a, at, now + duration, interval, Follows: true, Once: !cyclone) { Next = now });
            GolemPulsesLocked(player, g, now); return;
        }
        bool area = GolemStat(a.Stats, Stat.IsAreaDamage) != 0 || a.Effect is 136 or 349 or 2563 or 3347 or 10799 or 10800 or 869 or 4839 or 9927 or 9928;
        var centre = a.Effect is 3347 or 10799 or 10800 or 869 or 11994 or 11995
            or AscendedAbsolutionPrimary or AscendedAbsolutionZanaPrimary ? action.Aim : at;
        if (a.Effect is 9927 or 9928 && GolemStat(g.Own, Stat.HolyRelicTargetsNearestEnemy) != 0)
            centre = action.Victim?.Walk.Position(now) ?? action.Aim;
        if (a.Effect == 847 && g.Definition.Kind == "Spectre")
        {
            int radius = Math.Max(0, LivingCollision.Size(g.Monster));
            centre = LeapSlam.Landing(player.Layout, player.Barrier, player.SightBarrier, at, action.Aim,
                SkillsFor(player).BehaviourVariation(a.Effect), radius);
            area = true;
            if (centre != at)
            {
                g.Monster.Walk.Teleport(centre.X, centre.Y, now);
                player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(g.Id, g.Monster, centre, groundZ: 0));
            }
        }
        if (a.Effect == 1566 && g.Definition.Kind == "Spectre")
        {
            if (action.Victim is not { Hostile: true, Dead: false, Life: > 0 } flickerTarget
                || !ReferenceEquals(flickerTarget, player.Area.Monsters.GetValueOrDefault(action.Target))) return;
            var targetAt = flickerTarget.Walk.Position(now);
            int targetRadius = LivingCollision.Size(flickerTarget);
            int size = Math.Max(0, LivingCollision.Size(g.Monster));
            if (Dist(at, targetAt) > a.Attack.Range + targetRadius
                || !MinionHasClearShot(player, at, targetAt, targetRadius)) return;
            var landing = PickFlickerLanding(at, targetAt, targetRadius, at, (x, y) =>
                player.Layout.WalkableFor(x, y, size) && player.Barrier?.Contains((x, y)) != true
                && Dist((x, y), targetAt) <= a.Attack.Range + targetRadius
                && MinionHasClearShot(player, (x, y), targetAt, targetRadius), AreaRng(player));
            if (landing == at) return;
            g.Monster.Walk.Teleport(landing.X, landing.Y, now);
            player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(g.Id, g.Monster, landing, groundZ: 0));
            at = landing;
        }
        if (a.Effect == SpectreColdFlameDash && g.Definition.Kind == "Spectre")
        {
            centre = LeapSlam.Landing(player.Layout, player.Barrier, player.SightBarrier, at, action.Aim,
                SkillsFor(player).BehaviourVariation(a.Effect), LivingCollision.Size(g.Monster));
            area = true;
            if (centre != at)
            {
                g.Monster.Walk.Teleport(centre.X, centre.Y, now);
                player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(g.Id, g.Monster, centre));
                var stats = MergeSkillStats(g.Monster.Effects.Stats, a.Stats);
                int Own(uint key) => GolemStat(a.Stats, key);
                double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => g.Monster.Effects[key], Own);
                int radius = Math.Max(1, SkillArea.Radius(9, stats.GetValueOrDefault, spell: true));
                int steps = Math.Max(1, (int)Math.Ceiling(Dist(at, centre) / radius));
                System.Diagnostics.Debug.Assert(Own(Stat.BaseSkillEffectDuration) == 4000);
                for (int i = 0; i <= steps; i++)
                {
                    double fraction = i / (double)steps;
                    var spot = (at.X + (int)Math.Round((centre.X - at.X) * fraction), at.Y + (int)Math.Round((centre.Y - at.Y) * fraction));
                    if (player.Layout.WalkableFor(spot.Item1, spot.Item2, 0))
                        PlaceSkillChillingGroundLocked(player, spot, radius, duration, stats, proxy: true);
                }
            }
        }
        if (a.Effect == 869)
        {
            var end = action.Aim;
            if (player.Layout.WalkableFor(end.X, end.Y, Math.Max(0, LivingCollision.Size(g.Monster))))
            {
                g.Monster.Walk = player.NewMonsterWalk(g.Id, end.X, end.Y, g.Monster.Walk.Speed, LivingCollision.Size(g.Monster), false);
                player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(g.Id, g.Monster, end));
                centre = end;
            }
        }
        List<(uint Id, (int X, int Y) At)>? sunderHits = a.Effect == 5634 && g.Definition.Kind == "Spectre" ? [] : null;
        void ProcessContactTarget(uint id, SpawnedMonster m)
        {
            if (!m.Hostile || m.Dead || m.Life == 0 || m.NonTargetable) return;
            var hitAt = m.Walk.Position(now);
            if (area ? Dist(hitAt, centre) > a.Radius + LivingCollision.Size(m)
                : id != action.Target || Dist(hitAt, at) > a.Attack.Range + LivingCollision.Size(m) + 2) return;
            bool landed;
            if (a.Effect == VaalGargantuanWildStrike)
            {
                var element = SelectMonsterAttackElement(player, ref g.Monster.LastWildStrikeElement);
                landed = ResolveGolemHitLocked(player, g, a, id, m, now, 1, projectile: false, fireOnlySplash: false, out _, wildElement: element);
                if (landed) ReleaseSpectreWildStrike(player, g, a, id, m, at, now, element);
            }
            else landed = GolemHitLocked(player, g, a, id, m, now);
            if (landed) sunderHits?.Add((id, m.Walk.Position(now)));
            if (landed && a.Effect == CannibalMoltenStrike && g.Definition.Kind == "Spectre"
                && NamedProjectile(SkillsFor(player), CannibalMoltenChunk, lobbed: true) is { } magma)
            {
                int count = Math.Max(1, GolemStat(a.Stats, Stat.BaseNumberOfProjectiles))
                    + GolemStat(a.Stats, Stat.NumberOfAdditionalProjectiles);
                GolemLaunch(player, g, a with { Projectile = magma with { Count = count } }, hitAt, now, releaseFrom: hitAt);
            }
            if (landed && !area)
                GolemMeleeSplashLocked(player, g, a, id, m, now);
        }
        if (!area)
        {
            if (player.Area.Monsters.TryGetValue(action.Target, out var singleTarget))
                ProcessContactTarget(action.Target, singleTarget);
        }
        else
        {
            var candidates = SnapshotMonstersNear(player.Area, centre, a.Radius, now);
            for (int i = 0; i < candidates.Count; i++)
                ProcessContactTarget(candidates[i].Id, candidates[i].Monster);
        }
        if (sunderHits is { Count: > 0 })
        {
            var stats = MergeSkillStats(g.Monster.Effects.Stats, a.Stats);
            int radius = SkillArea.Radius(12, stats.GetValueOrDefault, spell: false);
            int damagePct = GolemStat(a.Stats, Stat.ShockwaveSlamExplosionDamagePlusPctFinal);
            System.Diagnostics.Debug.Assert(damagePct == -85);
            double more = Math.Max(0, 1 + damagePct / 100d);
            foreach (var (emitter, origin) in sunderHits)
                foreach (var (id, enemy) in SnapshotMonstersNear(player.Area, origin, radius, now))
                    if (id != emitter && Dist(enemy.Walk.Position(now), origin) <= radius + LivingCollision.Size(enemy))
                        ResolveGolemHitLocked(player, g, a, id, enemy, now, more, projectile: false);
        }
        if (a.Effect == 5493 && g.Definition.Kind == "Spectre" && !g.Pulses.Any(pulse => pulse.Ability.Effect == a.Effect))
        {
            int Own(uint key) => GolemStat(a.Stats, key);
            var stats = MergeSkillStats(g.Monster.Effects.Stats, a.Stats);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => g.Monster.Effects[key], Own);
            int more = Own(Stat.QuakeSlamFullyChargedExplosionDamagePlusPctFinal);
            int radius = SkillArea.Radius(28, stats.GetValueOrDefault, spell: false);
            System.Diagnostics.Debug.Assert(Own(Stat.BaseSkillEffectDuration) == 1800 && more == 25);
            double due = now + seconds;
            g.Pulses.Add(new(a with { Radius = radius }, centre, due, 1, Once: true)
            {
                Next = due,
                DamageMultiplier = Math.Max(0, 1 + more / 100d),
            });
        }
        if (a.Effect == 5268)
        {
            int baseDurationMs = GolemStat(a.Stats, Stat.BaseSkillEffectDuration);
            double duration = SkillDurationModifiers.Seconds(baseDurationMs > 0 ? baseDurationMs : 5000,
                _ => 0, key => GolemStat(a.Stats, key) + GolemStat(g.Own, key), DurationKinds(player, a.Effect));
            var (dps, unitDps, normalIncrease) = GolemHazardDamage(player, g, now,
                GolemStat(a.Stats, Stat.BaseFireDamageToDealPerMinute) / 60.0, area: true, DamageType.Fire);
            (dps, unitDps) = (dps * DoedreSewers.MinionDamageFactor(player), unitDps * DoedreSewers.MinionDamageFactor(player));
            if (duration > 0 && (dps > 0 || (unitDps > 0 && g.Definition.IsGolem)))
                g.Hazards.Add(new(a.Effect, at, now + duration, a.Radius, dps, DamageType.Fire,
                    UnitDamagePerSecond: unitDps, NormalDamageIncrease: normalIncrease) { LastAt = now });
        }
        if (a.Effect == 4839)
        {
            if (g.Abilities.FirstOrDefault(a => a.Effect == 5026) is { } nova)
            {
                // The released nova outlives its caster. Keep its supports and hit profile on this cast alone.
                var release = nova with { };
                if (MinionHitProfiles.TryGetValue(nova, out var novaProfile))
                    MinionHitProfiles.AddOrUpdate(release, novaProfile);
                ShatteringReleases.Add(release, SupportedSkill(player, g.Source));
                GolemLaunch(player, g, release, at, now, nova: true);
            }
            GolemDieLocked(player, g, now);
        }
        if (a.Effect == 10800) g.CorpseEmpowered = false;
        if (a.Effect == 10802) g.Combo = (g.Combo + 1) % 6;
        if (a.Effect == 7133 && g.Definition.Id == "RaiseZombieAltY") GolemDieLocked(player, g, now);
    }

    static void GolemMeleeSplashLocked(Player player, GolemState.Golem fighter,
        GolemState.Ability ability, uint targetId, SpawnedMonster target, double now)
    {
        if (!MinionMelee(player, ability)) return;
        int? animatedSplash = AnimatedMinionSplashPenalty(fighter);
        int SplashStat(uint n) => fighter.Monster.Mods.Effects[n] + GolemStat(ability.Stats, n);
        var regularSplash = animatedSplash is not null || MinionSupportMatches(ability.Effect, "SupportMeleeSplash")
            ? MeleeSplash.Settings(SplashStat, animatedSplash) : null;
        bool fireOnly = regularSplash is null && fighter.Definition.Kind == "RagingSpirit"
            && GolemStat(fighter.Player, Stat.SummonRagingSpiritMeleeSplashFireDamageOnly) != 0;
        if ((regularSplash ?? (fireOnly ? MeleeSplash.Settings(SplashStat, inherentDamagePct: 0) : null)) is not { } splash)
            return;
        var splashAt = target.Walk.Position(now);
        var spread = MinionDamageScale(ability, splash.More, splash.More);
        foreach (var (id, other) in SnapshotMonstersNear(player.Area, splashAt, splash.Radius, now,
            includeNonTargetable: true))
            if (id != targetId && other.Hostile && !other.Dead && other.Life > 0
                && Dist(other.Walk.Position(now), splashAt) <= splash.Radius + LivingCollision.Size(other))
                ResolveGolemHitLocked(player, fighter, spread, id, other, now, 1, false, fireOnly);
    }

    static (double DamagePerSecond, double UnitDamagePerSecond, int NormalDamageIncrease) GolemHazardDamage(
        Player player, GolemState.Golem g, double now, double intrinsicDamagePerSecond, bool area,
        DamageType? damageType = null)
    {
        RefreshGolemLocked(player, g, g.Player, now);
        return MinionHazardDamage(player, g, now, intrinsicDamagePerSecond, area, damageType: damageType);
    }

    static (double DamagePerSecond, double UnitDamagePerSecond, int NormalDamageIncrease) MinionHazardDamage(
        Player player, GolemState.Golem g, double now, double intrinsicDamagePerSecond, bool area,
        IReadOnlyDictionary<uint, int>? ownerStats = null, DamageType? damageType = null)
    {
        ownerStats ??= g.Player;
        var effects = g.Monster.Mods.Effects;
        if (damageType is DamageType dt && DamageStats.ProhibitedOverTime(dt, key => effects[key]))
            return (0, 0, 0);
        long increase = (long)effects[Stat.DamagePlusPct] - GolemRecentDamageIncrease(g, now)
            + (area ? effects[Stat.AreaDamagePlusPct] : 0);
        double dotMore = 1;
        if (damageType is DamageType typed)
        {
            increase += effects[Stat.DamageOverTimePlusPct];
            long dotMulti = effects[Stat.DotMultiplierPlus];
            switch (typed)
            {
                case DamageType.Fire:
                    increase += (long)effects[Stat.FireDamagePlusPct] + effects[Stat.ElementalDamagePlusPct]
                        + effects[Stat.BurnDamagePlusPct] + effects[Stat.FireDamageOverTimePlusPct];
                    dotMulti += effects[Stat.FireDotMultiplierPlus];
                    dotMore *= Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportBurningDamagePlusPctFinal) / 100d)
                        * Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportGemElementalDamagePlusPctFinal) / 100d);
                    break;
                case DamageType.Cold:
                    increase += (long)effects[Stat.ColdDamagePlusPct] + effects[Stat.ElementalDamagePlusPct]
                        + effects[Stat.ColdDamageOverTimePlusPct];
                    dotMulti += effects[Stat.ColdDotMultiplierPlus];
                    dotMore *= Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportGemElementalDamagePlusPctFinal) / 100d);
                    break;
                case DamageType.Lightning:
                    increase += (long)effects[Stat.LightningDamagePlusPct] + effects[Stat.ElementalDamagePlusPct];
                    dotMore *= Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportGemElementalDamagePlusPctFinal) / 100d);
                    break;
                case DamageType.Chaos:
                    increase += (long)effects[Stat.ChaosDamagePlusPct] + effects[Stat.ChaosDamageOverTimePlusPct];
                    dotMulti += effects[Stat.ChaosDotMultiplierPlus];
                    dotMore *= Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportVoidManipulationChaosDamagePlusPctFinal) / 100d);
                    break;
                case DamageType.Physical:
                    increase += (long)effects[Stat.PhysicalDamagePlusPct] + effects[Stat.PhysicalDamageOverTimePlusPct];
                    dotMulti += effects[Stat.PhysicalDotMultiplierPlus];
                    break;
            }
            dotMore *= Math.Max(0, 1 + dotMulti / 100d)
                * Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportEfficacyDamageOverTimePlusPctFinal) / 100d)
                * Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportRapidDecayDamageOverTimePlusPctFinal) / 100d)
                * Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportReducedDurationDamagePlusPctFinal) / 100d)
                * (area ? Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportAreaConcentrateAreaDamagePlusPctFinal) / 100d) : 1);
        }
        int normalIncrease = ActorScale.Saturate(increase);
        double more = MinionTacticsBaseDamage(player, g, now, ownerStats) * Math.Max(0, 1 + GolemStat(g.Own, Stat.ActiveSkillMinionDamagePlusPctFinal) / 100.0)
            * Math.Max(0, 1 + GolemStat(g.Own, Stat.SupportMinionDamagePlusPctFinal) / 100.0)
            * dotMore
            * (1 + GolemStat(g.Auras, RadiantDamage) / 100d)
            * MindlessAggressionDamage(ownerStats)
            * LoyalFewDamageDealt(player, ownerStats, now)
            * MinionNecromancerCorpseDamage(g.Monster.Effects)
            * Math.Max(0, 1 + GolemTether(g.Player, "damage") / 100.0)
            * (IsHeraldAura(g.Definition.Id) ? LoneMessengerHeraldMinionMore(g.Player) : 1)
            * HeraldLifeReservationDamageMore(player, HeraldAuraForMinion(player, g), ownerStats)
            * (g.Monster is { } self && MonsterOnLowLife(self) ? Math.Max(0, 1 + GolemStat(ownerStats, Stat.MinionDamagePlusPctFinalWhileOnLowLifeFromCatarinaBloodline) / 100d) : 1);
        double increasedMultiplier = Math.Max(0, 1 + normalIncrease / 100.0);
        double factor = increasedMultiplier * more;
        return (intrinsicDamagePerSecond * factor,
            intrinsicDamagePerSecond * more, normalIncrease);
    }

    static void SpectreWarpLocked(Player player, GolemState.Golem g, GolemState.Action action, double now)
    {
        var a = action.Ability;
        var origin = g.Monster.Walk.Position(now);
        if (!action.WarpArrival)
        {
            if (MonsterSkills.Landing(player, g.Monster, origin, action.Aim) is not { } end || end == origin
                || player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(origin, end, sight, 1)
                || ClientPathfinder.Line(origin, end).Any(player.Barrier.Contains)) return;
            double speed = g.Monster.Walk.Speed;
            int walkMs = speed > 0 ? (int)Math.Min(int.MaxValue, 1000 * Dist(origin, end) / speed) : 0;
            double delay = .1 + SkillDurationModifiers.Seconds(walkMs,
                key => g.Monster.Effects[key], key => GolemStat(a.Stats, key));
            g.Pending = action with { Aim = end, At = now + delay, WarpArrival = true };
            return;
        }
        var destination = action.Aim;
        if (!player.Layout.WalkableFor(destination.X, destination.Y, LivingCollision.Size(g.Monster))
            || player.Barrier.Contains(destination)) return;
        g.Monster.Walk.Teleport(destination.X, destination.Y, now);
        player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(g.Id, g.Monster, destination, groundZ: 0));
        foreach (var centre in new[] { origin, destination })
            foreach (var (id, target) in SnapshotMonstersNear(player.Area, centre, a.Radius, now))
                if (Dist(target.Walk.Position(now), centre) <= a.Radius + LivingCollision.Size(target))
                    GolemHitLocked(player, g, a, id, target, now);
    }

    static void GolemPulsesLocked(Player player, GolemState.Golem g, double now)
    {
        foreach (var pulse in g.Pulses.ToArray())
        {
            int catchup = 0;
            while (pulse.Next <= Math.Min(now, pulse.Until) && catchup++ < 16)
            {
                double contact = pulse.Next;
                var centre = pulse.Follows ? g.Monster.Walk.Position(contact) : pulse.At;
                foreach (var (id, m) in SnapshotMonstersNear(player.Area, centre, pulse.Ability.Radius, contact,
                    includeNonTargetable: true))
                {
                    if (!m.Hostile || m.Dead || pulse.Once && pulse.Hit.Contains(id)
                        || Dist(m.Walk.Position(contact), centre) > pulse.Ability.Radius + LivingCollision.Size(m)) continue;
                    if (ResolveGolemHitLocked(player, g, pulse.Ability, id, m, now, pulse.DamageMultiplier, projectile: false))
                        pulse.Hit.Add(id);
                }
                pulse.Next += pulse.Interval;
            }
            if (pulse.Next > pulse.Until) g.Pulses.Remove(pulse);
        }
    }

    static GolemState.Ability RefreshReservedElements(Player player, GolemState.Golem g,
        GolemState.Ability accepted, GolemState.Ability current, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        if (accepted.Effect != ElementalHitCloneShot && accepted.RandomAddedElement is null && accepted.WeaponRollSeed is null)
            return current;
        var prismatic = DamageType.Fire;
        if (accepted.Effect == ElementalHitCloneShot)
            prismatic = new[] { DamageType.Fire, DamageType.Cold, DamageType.Lightning }.First(type =>
                GolemStat(accepted.Stats, Stat.Of($"elemental_hit_cannot_roll_{type.ToString().ToLowerInvariant()}_damage")) == 0);
        return BuildGolemAbilities(player, g.Monster.Variety!, g.Monster.Level, g, playerStats, now, null,
            prismatic, accepted.RandomAddedElement, accepted.WeaponRollSeed)
            .FirstOrDefault(ability => ability.Effect == accepted.Effect) ?? current;
    }

    static bool MinionAbilityCanReach(Player player, SpawnedMonster target, GolemState.Ability ability) =>
        MonsterFlight.IsMeleeReachable(target) || !MinionMelee(player, ability);

    public static bool GolemHitLocked(Player player, GolemState.Golem g,
        GolemState.Ability a, uint id, SpawnedMonster target, double now)
        => ResolveGolemHitLocked(player, g, a, id, target, now, 1, false);

    static bool ResolveGolemHitLocked(Player player, GolemState.Golem g,
        GolemState.Ability a, uint id, SpawnedMonster target, double now, double deliveryMore, bool projectile,
        bool fireOnlySplash = false, double consumedCorruptedBlood = 0,
        int stunThresholdReduction = 0) =>
        ResolveGolemHitLocked(player, g, a, id, target, now, deliveryMore, projectile, fireOnlySplash, out _,
            consumedCorruptedBlood: consumedCorruptedBlood, stunThresholdReduction: stunThresholdReduction);

    static bool ResolveGolemHitLocked(Player player, GolemState.Golem g,
        GolemState.Ability a, uint id, SpawnedMonster target, double now, double deliveryMore, bool projectile,
        bool fireOnlySplash, out bool blocked, double? projectileDistance = null, DamageRange projectileAddedFire = default,
        bool piercedTarget = false, bool committedCast = false, bool fuseBlast = false,
        DamageType? wildElement = null, bool wildFollowUp = false, double consumedCorruptedBlood = 0,
        int stunThresholdReduction = 0)
    {
        blocked = false;
        if (!projectile && !wildFollowUp && !MinionAbilityCanReach(player, target, a)) return false;
        SupportedGem? releasedByShattering = null;
        if (a.Effect == 5026) ShatteringReleases.TryGetValue(a, out releasedByShattering);
        if (InGracePeriod(player) || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || releasedByShattering is null && !GolemCurrent(player, g) || !CurrentGameWork || target.Dead || target.Invulnerable || !target.Hostile
            || target.WorldHidden || ArenaHazards.Untargetable(player, target)
            || player.Area.Monsters.GetValueOrDefault(id) != target
            || g.Monster.SummonerId is not null && !SpectreChildStillOwned(player, g)
            || g.Definition.Kind == "HolyArmament" && !IsHolyArmamentTarget(player, g, id, target)) return false;
        using var scope = new PlayerStatScope(player, fresh: true);
        var currentPlayer = CharacterPlayerStats(player);
        var supported = releasedByShattering;
        var current = a;
        if (releasedByShattering is null)
        {
            ExpireMinionChargesLocked(player, g, now);
            RefreshGolemLocked(player, g, currentPlayer, now);
            if (!GolemCurrent(player, g) || g.Monster.Dead || g.Monster.Life == 0) return false;
            var source = CurrentPlayerSkillSourceLocked(player, g.Source);
            supported = SupportedSkill(player, g.Source);
            if (source is null || !source.Active || source.Effect != g.Definition.Effect
                || g.Abilities.FirstOrDefault(ability => ability.Effect == a.Effect) is not { } live) return false;
            current = live;
        }
        if (supported is null || !supported.RequirementsMet || supported.Level <= 0 || supported.Quality < 0
            || supported.Effect != g.Definition.Effect) return false;
        current = RefreshReservedElements(player, g, a, current, currentPlayer, now);
        if ((fuseBlast || !projectile && a.Effect == SpectreDockhandIceShot) && MinionHitProfiles.TryGetValue(current, out var areaProfile)
            && areaProfile.ContactArea is { } contactArea)
            current = contactArea;
        if (wildElement is { } selected && MinionHitProfiles.TryGetValue(current, out var wild)
            && wild.WildStrike?.TryGetValue(selected, out var variant) == true)
            current = wildFollowUp ? variant.FollowUp : variant.Strike;
        if (MinionHitProfiles.TryGetValue(current, out var baseProfile)
            && baseProfile.AgainstAbyssal is { } againstAbyssal && IsAbyssalMonster(target))
            current = againstAbyssal;
        if (MinionHitProfiles.TryGetValue(current, out baseProfile)
            && baseProfile.AgainstIgnited is { } againstIgnited && target.Ignites.IgnitedAt(now))
            current = againstIgnited;
        if (MinionHitProfiles.TryGetValue(current, out var currentProfile)
            && currentProfile.AgainstBlinded is { } againstBlinded && Blinded(player, id, now))
            current = againstBlinded;
        if (piercedTarget && MinionHitProfiles.TryGetValue(current, out var piercingProfile)
            && piercingProfile.AgainstPierced is { } pierced)
            current = pierced;
        var accepted = a;
        if (releasedByShattering is null && !committedCast) a = CurrentMinionHit(a, current);
        if (target.HasCurses)
        {
            target.Curses.Expire(now, rewardSouls: target is { Hostile: true, Dead: false, Life: > 0 });
            GrantHexSoulsLocked(player, target, now);
        }
        // Retail PoE 3.29: minion and golem attacks always hit and ignore evasion.
        var effects = g.Monster.Mods.Effects;
        bool attackHit = !a.Attack.Spell && !a.Attack.Secondary;
        bool cannotBlockOrSuppress = a.Attack.CannotBeBlockedDodgedOrSuppressed
            || TargetStateModifiers.CannotBeBlockedOrSuppressed(target, now, g.Id, effects.Stats, a.Stats);
        blocked = !a.Attack.Secondary && !cannotBlockOrSuppress && MonsterBlocks(target, AreaRng(player), a.Attack.Spell, now,
            supported.Stats, effects.Stats, projectile, g.Id, attackHit ? g.Weapon : null);
        if (effects[Stat.DealNoDamageWhenNotOnLowLife] != 0 && !MonsterOnLowLife(g.Monster)) return true;
        double shieldLeechDamage = MinionShieldLeechDamageFactor(g, a, now);
        if (shieldLeechDamage != 1) a = MinionDamageScale(a, shieldLeechDamage, shieldLeechDamage);
        double doedre = currentPlayer.TryGetValue(Stat.DoedreAuraDamagePlusPctFinal, out int penalty)
            ? Math.Max(0, 1 + penalty / 100d) : DoedreSewers.MinionDamageFactor(player);
        double ailmentFactor = doedre * MinionTacticsDamage(player, g, id, target, now)
            * MapMinionDamageFactor(player) * deliveryMore;
        bool chilled = target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0;
        bool fullLife = MonsterOnFullLife(g.Monster);
        bool controlledBlaze = supported.Stats.ContainsKey(Stat.SupportRecentIgnitesDamagePerRecentIgnitePlusPctFinal)
            && MinionMelee(player, a);
        int recentIgnites = controlledBlaze ? RecentMinionSkillIgnites(g, a.Effect, now) : 0;
        if (supported.Stats.GetValueOrDefault(Lifetap.DamageStat) is int lifeMore and not 0
            && MinionLifetaps.TryGetValue(g, out var tap) && tap.ActiveAt(now))
            ailmentFactor *= Math.Max(0, 1 + lifeMore / 100d);
        ailmentFactor *= ControlledBlazeDamageFactor(supported.Stats, recentIgnites);
        double factor = ailmentFactor * SappedDamageFactor(g.Monster, now);
        int burningMore = GolemStat(a.Stats, Stat.FlameWhipDamagePlusPctFinalVsBurningEnemies);
        if (burningMore != 0 && BurningTarget(player, target, now))
            factor *= Math.Max(0, 1 + burningMore / 100d);
        if (!a.Attack.Spell && !a.Attack.Secondary && projectileDistance is double distance
            && (effects[Stat.KeystonePointBlank] != 0 || GolemStat(a.Stats, Stat.KeystonePointBlank) != 0))
            factor *= WardBreakEffects.PointBlank(distance);
        if (projectile && projectileDistance is double travel && !a.Attack.Spell && !a.Attack.Secondary
            && g.Weapon is { Bow: true })
        {
            // The original bow uses arrow travel. Its Foulborn variant measures from the attacker at contact.
            int close = effects[Stat.UniqueChinSolCloseRangeBowDamagePlusPctFinal];
            int far = effects[Stat.UniqueFoulbornChinSolNotCloseRangeBowDamagePlusPctFinal];
            if (close != 0 && TargetAccuracy.InCloseRange(travel)) factor *= DamageFactor(close);
            if (far != 0 && !TargetAccuracy.InCloseRange(Dist(g.Monster.Walk.Position(now), target.Walk.Position(now))))
                factor *= DamageFactor(far);
        }
        if (supported.Stats.ContainsKey(Stat.SupportDamageWhileOnFullLifePlusPctFinal)
            || supported.Stats.ContainsKey(Stat.SupportDebilitateHitDamagePlusPctFinalPerPoisonStack)
            || supported.Stats.ContainsKey(Stat.SupportPowerChargeOnCritDamagePlusPctFinalPerPowerCharge)
            || supported.Stats.ContainsKey(Stat.EnduranceChargeOnMeleeStunDamagePlusPctFinalPerEnduranceCharge)
            || supported.Stats.ContainsKey(Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal)
            || supported.Stats.ContainsKey(Stat.SupportExecutionerDamageVsEnemiesOnLowLifePlusPctFinal))
            factor *= ConditionalSupportMore(supported.Stats, attack: !a.Attack.Spell,
                chilled: chilled,
                lowLife: MonsterOnLowLife(target),
                fullLife: fullLife, lifetap: false, poisonStacks: target.Poisons.Stacks(now),
                powerCharges: MinionEffectiveCharges(g, currentPlayer, effects.Stats, ChargeType.Power),
                enduranceCharges: MinionEffectiveCharges(g, currentPlayer, effects.Stats, ChargeType.Endurance));
        if (MonsterOnLowLife(target))
            ailmentFactor *= Math.Max(0, 1 + GolemStat(supported.Stats, Stat.SupportExecutionerDamageVsEnemiesOnLowLifePlusPctFinal) / 100d);
        if (chilled)
            ailmentFactor *= Math.Max(0, 1 + GolemStat(supported.Stats, Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal) / 100d);
        if (!a.Attack.Spell && !a.Attack.Secondary && fullLife)
            ailmentFactor *= Math.Max(0, 1 + GolemStat(supported.Stats, Stat.SupportDamageWhileOnFullLifePlusPctFinal) / 100d);
        if (!a.Attack.Spell && !a.Attack.Secondary && g.Definition.Kind == "Spectre" && g.Monster.Variety?.Id is
            ("Metadata/Monsters/LeagueAzmeri/SpecialCorpses/DualstrikeDemonMid" or
             "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/DualstrikeDemonHigh"))
            factor *= Math.Max(0, 1 + GolemStat(currentPlayer, Stat.AttackDamagePlusPctFinalFromRage) / 100d);
        if (g.Definition.Kind == "Carrion")
        {
            var here = g.Monster.Walk.Position(now);
            int nearby = player.Minions.All.Count(m => !player.Golems.All.ContainsKey(m.Id) && !m.Monster.Dead && Dist(here, m.Monster.Walk.Position(now)) <= 60);
            double nearbyMore = 1 + Math.Min(GolemStat(g.Own, Stat.BoneGolemDamagePlusPctFinalPerNonGolemMinionNearby) * nearby,
                GolemStat(g.Own, Stat.BoneGolemDamagePerNonGolemMinionNearbyMaximumPct)) / 100.0;
            factor *= nearbyMore;
            ailmentFactor *= nearbyMore;
            if (a.Effect == 10802 && g.Combo >= 3) factor *= 1 + GolemStat(a.Stats, Stat.BoneGolemDamagePlusPctFinalAfterThirdComboIndex) / 100.0;
        }
        bool prey = IsPrey(player, g.Own, id, target, now);
        int roll = a.RepeatCriticalRoll ?? (effects[MinionCritProhibition] == 0 && effects[Stat.AlwaysCrit] == 0 ? AreaRng(player).Next(10_000) : 0);
        MinionHitProfiles.TryGetValue(a, out var profile);
        var against = MinionContactEffects(player, g, a, profile, id, target, now, projectile);
        bool critical = CanCritTarget(target, effects.Stats, now) && !GolemCannotCrit(a, g.Monster.Mods)
            && (effects[Stat.AlwaysCrit] != 0 || AlwaysCritShockedTarget(target, effects.Stats, a.Stats, now)
                || roll < GolemCriticalChanceCore(a, g.Monster.Mods,
                    ActorScale.Saturate(against.CritChanceIncreased + IcicleMineCriticalChance(target, now)
                        + (prey ? GolemStat(g.Own, Stat.SupportMinionFocusFireCriticalStrikeChancePlusPctVsFocusedTarget) : 0)),
                    ActorScale.Saturate(against.BaseCritPermyriad + HitCurseStat(target, Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf, now)),
                    against.CritChanceMoreFactor) + BrittleCriticalChance(target, now));
        if (critical && !target.Effects.NoExtraCriticalDamage
            && !CriticalHitsDealNoExtraDamage(effects.Stats, a.Stats,
                a.Attack.Spell || a.Attack.Secondary ? null : g.Weapon?.LocalSources))
        {
            double criticalBonus;
            if (effects[Stat.CriticalStrikeMultiplierIs300] != 0)
                criticalBonus = 2.0;
            else
            {
                double witherBonus = GolemStat(currentPlayer, Stat.MinionsHavePlusPctCriticalStrikeMultiplierPerWitherOnEnemies);
                if (witherBonus != 0) witherBonus *= ReadWithered(target, now).Count;
                criticalBonus = (g.Monster.Variety?.Row is 10220 or 10221 or 10222 ? .5 : .3) + ((long)g.Monster.Mods.Effects[Stat.BaseCriticalStrikeMultiplierPlus]
                    + g.Monster.Mods.Effects[Stat.Of("critical_strike_multiplier_+")]
                    + (double)against.CritMultiplierPlus
                    + GolemBlockCriticalMultiplier(player, g, now)
                    + (now - g.LastNonCriticalHitAt is >= 0 and <= RecentEvents.WindowSeconds
                        ? effects[Stat.CriticalStrikeMultiplierPlusIfHaveDealtNonCritRecently] : 0)
                    + MinionCriticalMultiplier(a, g)
                    + HitCurseStat(target, Stat.EnemyAdditionalCriticalStrikeMultiplierAgainstSelf, now) + witherBonus
                    + (prey ? GolemStat(g.Own, Stat.SupportMinionFocusFireCriticalStrikeMultiplierPlusVsFocusedTarget) : 0)) / 100.0;
            }
            if (criticalBonus > 0)
                criticalBonus *= 1 - Math.Clamp(target.Effects[Stat.BaseSelfCriticalStrikeMultiplierMinusPct], 0, 100) / 100d;
            factor *= 1 + criticalBonus;
        }
        int extraDoubleDamage = ActorScale.Saturate((long)MinionDoubleDamageChanceLocked(player, g, fullLife, now)
            + HighImpactDoubleDamage(target, now) + a.RepeatDoubleDamageChance + against.DoubleDamageChance);
        var addedFire = ImmolateAddedFire(player, supported.Stats, target, now).Add(projectileAddedFire);
        var weaponLocal = !a.Attack.Spell && !a.Attack.Secondary ? g.Weapon?.LocalSources : null;
        AllyContact contact = default;
        if (profile is { CheckContact: true })
        {
            contact = MinionDamageAtContact(player, g, a, profile, target, now,
                MinionEffectiveCharges(g, currentPlayer, effects.Stats, ChargeType.Frenzy));
            factor *= contact.HitMore;
            if (contact.ColdAsFire != 0) against = against with { ColdAsExtraFirePct = contact.ColdAsFire };
        }
        DamageRange addedLightning = default;
        if (!a.Attack.Spell && !a.Attack.Secondary && g.RecentShockedKills is { } kills)
        {
            while (kills.TryPeek(out double killedAt) && now - killedAt > RecentEvents.WindowSeconds) kills.Dequeue();
            addedLightning = new DamageRange(effects[Stat.MinimumAddedLightningDamagePerShockedEnemyKilledRecently],
                effects[Stat.MaximumAddedLightningDamagePerShockedEnemyKilledRecently]).Scale(kills.Count);
        }
        var hitPacket = MinionHitAgainst(a, profile, target, now, addedFire, MasterOfMetalAddedPhysical(g.Auras, target),
            addedLightning, against, contact);
        if (contact.ChaosMore != 0)
            hitPacket = hitPacket.Select((type, range) => type == DamageType.Chaos ? range.Scale(DamageFactor(contact.ChaosMore)) : range);
        int bloodlust = GolemStat(g.Own, Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies);
        if (bloodlust != 0 && !a.Attack.Secondary && target.Bleeds.IgnitedAt(now))
            hitPacket = hitPacket.ScalePhysicalOrigin(1 + bloodlust / 100d);
        if (consumedCorruptedBlood > 0)
            hitPacket = hitPacket.Add(DamageType.Physical, new(consumedCorruptedBlood, consumedCorruptedBlood));
        var rolled = GolemRollHit(hitPacket.Scale(factor), effects, a.Attack.Spell, AreaRng(player),
            fullLife, SkeletonWeaponTripleDamage(player, g, a, now), extraDoubleDamage, weaponLocal,
            a.Stats, critical, chilled, a.Radius > 0 || profile is { AreaSkill: true }, profile is { ElementalSkill: true });
        var random = AreaRng(player);
        if (!blocked && projectile && MonsterAvoidsProjectile(target, random)) return false;
        if (!blocked && !a.Attack.Spell && !a.Attack.Secondary)
            TryConsumeHallowingFlameLocked(player, target, ref rolled, now, isMinion: true);
        if (fireOnlySplash) rolled = DamagePacket.Empty.Add(DamageType.Fire, rolled[DamageType.Fire]);
        bool coldOnly = GolemStat(currentPlayer, Stat.MinionDealNoNonColdDamage) != 0;
        if (coldOnly) rolled = ColdOnlyMinionHit(rolled);
        int projectileTaken = projectile ? ProjectileCurseStat(target, Stat.ProjectileDamageTakenPlusPct, now) : 0;
        var (damage, _, mitigated, takenRules) = ResolveMinionDamage(g, a, profile, supported.Stats, currentPlayer,
            target, now, rolled, critical, cannotBlockOrSuppress, against, projectileTaken, random);
        bool melee = MinionMelee(player, a);
        if (blocked)
        {
            if (damage > 0 && !a.Attack.Secondary)
            {
                double blockPhysShare = rolled[DamageType.Physical].Min / Math.Max(1, rolled.MinTotal);
                double blockStunning = effects[Stat.CannotStun] != 0 || critical && mitigated[DamageType.Cold].Min > 0
                    ? 0 : HitReaction.StunningDamage(damage, blockPhysShare, melee);
                var blockStun = new StunHit(blockStunning,
                    ActorScale.Saturate((long)g.Monster.Mods.Effects[Stat.BaseStunThresholdReductionPlusPct]
                        + stunThresholdReduction),
                    g.Monster.Mods.Effects[Stat.BaseStunDurationPlusPct],
                    Melee: melee, BaseSeconds: GolemStat(a.Stats, Stat.SupportRuthlessBigHitStunBaseDurationOverrideMs) / 1000d)
                {
                    MonsterAttacker = true,
                    HasEnergyShield = MonsterEnergyShieldOf(target).Current > 0,
                };
                TryBlockedMonsterFlinchLocked(player, id, target, blockStun, now, random);
            }
            if (MonsterBlockedDamagePct(target) == 0) return false;
        }
        bool targetHadEs = MonsterEnergyShieldOf(target).Current > 0;
        var from = g.Monster.Walk.Position(now);
        var to = target.Walk.Position(now);
        var cull = Cull.Of(effects.Stats, a.Stats, critical, a.Attack.Spell).WithWeapon(g.Weapon?.LocalSources);
        bool conditionalWeaponCull = !a.Attack.Spell && !a.Attack.Secondary
            && (effects[Stat.CullingStrikeOnBurningEnemies] != 0 && BurningTarget(player, target, now)
                || effects[Stat.CullingStrikeOnFrozenEnemies] != 0
                    && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0);
        cull = cull with
        {
            Threshold = Math.Max(conditionalWeaponCull ? 10 : 0, Math.Max(cull.Threshold, MinionCullLocked(player, g, from, now).Threshold)),
            MinionRecipient = g,
            CannotKill = cull.CannotKill || MinionIgniteKillRule(currentPlayer, target, now).CannotKill,
        };
        int chaosDamage = MonsterHitChaosDamage(target, mitigated, a.Attack.Spell, now, damage,
            takenRules);
        if (blocked)
        {
            ApplyMonsterBlockedDamageLocked(player, target, MonsterBlockedDamagePct(target), damage, chaosDamage, now,
                allyAt: from, cannotKill: cull.PreventsKill(target, now), byMinion: true);
            return false;
        }
        var impale = MinionImpaleContact(target, a, effects.Stats, g.Weapon, rolled, critical,
            profile?.TargetContext.Melee ?? melee, now, random);
        bool targetWasFullLife = MonsterOnFullLife(target);
        var curseStats = attackHit && damage > 0 && target.HasCurses ? target.Curses.StatsAt(now) : null;
        var recovery = profile?.Recovery;
        var leech = MinionHitLeech(recovery, target, now, mitigated, damage, critical,
            curseStats?.GetValueOrDefault(Stat.LifeLeechOnAnyDamageWhenHitByAttackPermyriad) ?? 0);
        if (leech.Life > 0 && effects[Stat.CannotLeechWhenOnLowLife] != 0 && MonsterOnLowLife(g.Monster)) leech.Life = 0;
        var ailmentHit = MinionAilmentConditions(player, target, now, attackHit,
            a.Attack.Spell, critical, targetWasFullLife, chaosDamage,
            key => ActorScale.Saturate((long)effects[key] + GolemStat(a.Stats, key)), weaponLocal);
        if (ApplyMonsterHitCoreLocked(player, target, damage, rampageSource: null, playerStats: null,
            allyAt: from, cull: cull, cullPlayer: null, chaosDamage: chaosDamage, impale: impale,
            critical: critical, breakdown: mitigated,
            ignoresProximityShield: GolemStat(a.Stats, Stat.IgnoresProximityShield) != 0) is not { } hit) return false;
        if (target.Hostile) RecordMinionItemHit(g, now, critical);
        if (!critical) g.LastNonCriticalHitAt = now;
        else if (!a.Attack.Secondary && effects[Stat.OnslaughtOnCritDurationMs] is > 0 and var onslaught)
            GainMinionOnslaughtLocked(player, g, now, onslaught / 1000d);
        if (!a.Attack.Secondary)
            MinionUnholyMightOnSpellHitLocked(player, g, a.Attack.Spell,
                currentPlayer.GetValueOrDefault(Stat.MinionsChanceToGainUnholyMightOnSpellHit4SecondsPct), now);
        if (damage > 0)
            MinionGainsOnHitLocked(player, g, recovery, id, target, now,
                curseStats?.GetValueOrDefault(Stat.LifeGrantedWhenHitByAttacks) ?? 0);
        if (attackHit && hit.Life == 0 && g.Definition.Kind == "AnimatedGuardian")
            GuardianWeaponSoulEaterOnKillLocked(player, g, target, now);
        if (damage > 0 && (leech.Life > 0 || leech.Shield > 0))
            GrantMinionHitLeech(player, g, target, now, leech, recovery, attackHit, melee, critical);
        if (!target.Dead && damage > 0) MinionExposureOnHitLocked(g.Own, target, mitigated, now, AreaRng(player));
        if (hit.StageStarts)
        { CommitBossStage(player, id, target, now); hit = hit with { StageStarts = false }; }
        ushort flags = MonsterHitFlags(blocked: false, critical);
        byte kind = 3, angle = HitAngle(to.X - from.X, to.Y - from.Y);
        ushort knockbackSpeed = 0, knockbackDistance = 0;
        int attackKnockback = !a.Attack.Spell && !a.Attack.Secondary
            ? GolemStat(g.Player, Stat.MinionAttackHitsKnockbackChancePct) : 0;
        if (projectile && !a.Attack.Spell && g.Weapon is { Bow: true }
            && (effects[Stat.UniqueChinSolCloseRangeKnockback] != 0
                || weaponLocal?.GetValueOrDefault(Stat.UniqueChinSolCloseRangeKnockback) > 0)
            && TargetAccuracy.InCloseRange(Dist(from, to))) attackKnockback += 100;
        if (damage > 0
            && ((long)effects[KnockbackChanceStat] + GolemStat(a.Stats, KnockbackChanceStat) + attackKnockback > 0
                || (long)effects[Stat.GlobalKnockback] + GolemStat(a.Stats, Stat.GlobalKnockback) != 0)
            && KnockbackOnHitLocked(player, target, effects.Stats, a.Stats, now, random,
                origin: from, attackerSize: LivingCollision.Size(g.Monster), extraChance: attackKnockback))
        {
            ConsumeNativeKnockbackLocked(target, ref flags, ref kind, ref angle, out knockbackSpeed, out knockbackDistance);
            if (MinionMelee(player, a) && RandomRolls.Chance(effects[Stat.UniqueAddPowerChargeOnMeleeKnockbackPct], 100, random))
                GrantMinionChargeLocked(player, g, ChargeType.Power, 1, now);
        }
        // Immediate kind 3 reaches the attacker's native result consumer; 0xffff never supplies a consuming action.
        player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionHit(g.Id, 0xffff, id,
            flags: flags, kind: kind, code: HitCode(mitigated), angle: angle, u3c: knockbackSpeed, u3e: knockbackDistance),
            null, id, target, WorldId: g.Id));
        PhantasmsOnHitLocked(player, target, g.Source, now, AreaRng(player), g);
        HitLandedLocked(player, target, critical, a.Attack.Spell, a.Stats, CombatActors.Minion, at: now, damage: mitigated,
            monsterId: id, enemyWasFullLife: targetWasFullLife);
            if (GolemStat(a.Stats, Stat.DebilitateOnHitMs) is > 0 and var debilitateMs)
                ApplyDebilitateLocked(player, id, target, now, debilitateMs / 1000d, caster: g.Id);
        if (melee && damage > 0) MinionFortifyOnHitLocked(player, g, target, rolled, a.Stats, now, random);
        double physicalShare = rolled[DamageType.Physical].Min / Math.Max(1, rolled.MinTotal);
        double stunning = effects[Stat.CannotStun] != 0 || critical && mitigated[DamageType.Cold].Min > 0
            ? 0 : HitReaction.StunningDamage(damage, physicalShare, melee);
        var stun = AllyStunModifiers(new StunHit(stunning, Melee: melee,
            BaseSeconds: GolemStat(a.Stats, Stat.SupportRuthlessBigHitStunBaseDurationOverrideMs) / 1000d)
        {
            MonsterAttacker = true,
            HasEnergyShield = targetHadEs,
        }, effects, a.Stats, targetWasFullLife, critical);
        stun = stun with { ThresholdReductionPct =
            ActorScale.Saturate((long)stun.ThresholdReductionPct + stunThresholdReduction) };
        // WithMinionItemStun reads the combined gear, inherited and support chance from
        // GolemModifiers. Keep the separate callback only for support-only actors.
        if (melee && !HasMinionChargeSources(g))
        {
            int gain = GolemStat(supported.Stats, Stat.GainEnduranceChargeOnMeleeStun) != 0 ? 100
                : GolemStat(supported.Stats, Stat.GainEnduranceChargeOnMeleeStunPct);
            if (gain > 0)
                stun = stun with { OnStun = () =>
                {
                    if (RandomRolls.Chance(gain, 100, random)) GrantMinionChargeLocked(player, g, ChargeType.Endurance, 1, now);
                } };
        }
        if (stun.LifeGainedOnStun is > 0 and var lifeGain)
            stun = stun with { OnStun = stun.OnStun + (() => RecoverMinionLifeLocked(player, g, lifeGain)) };
        var monsterEffects = g.Monster.Mods.Effects;
        int leechingShockEffect = effects[Stat.ShockEffectPlusPctWhileEsLeeching] is int shockEffect and not 0
            && MinionShieldLeeching(g, now) ? shockEffect : 0;
        var abilityStats = attackHit && g.Weapon is { } weapon
            ? WithWeaponHandDebuffStats(a.Stats, monsterEffects.Stats, weaponLocal, weaponClass: weapon.ItemClass) ?? a.Stats
            : a.Stats;
        int GolemRaw(uint key) => ActorScale.Saturate((long)monsterEffects[key] + GolemStat(abilityStats, key)
            + (key == Stat.ShockEffectPlusPct ? leechingShockEffect : 0));
        Func<uint, int> golemRaw = GolemRaw;
        int Golem(uint name) => ailmentHit.Adjust(name, PanelStats.Of(name, golemRaw));
        double ailmentArea = golemRaw(Stat.ElementalStatusEffectAuraRadius) > 0
            ? SkillArea.Modifier(golemRaw, a.Attack.Spell) : 1;
        var appliedAilments = target.Ailments.Inflict(mitigated, critical, AilmentThresholdOf(target), now, Golem,
            n => target.Effects[n], AreaRng(player), ailmentArea,
            coldTakenFromChill: Golem(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0);
        if (target.Hostile && appliedAilments.Count > 0 && WatchesItemEvent(g, GearCondition.FrozeEnemy)
            && appliedAilments.Any(ailment => ailment.Kind == MonsterElementalAilments.Kind.Freeze))
            MinionItemEvents.GetOrCreateValue(g).Record(StatConditions.FrozeEnemy, now);
        if (target.Hostile && effects[Stat.DamagePlusPctIfYouHaveShockedRecently] != 0
            && appliedAilments.Any(ailment => ailment.Kind == MonsterElementalAilments.Kind.Shock))
            g.LastShockedEnemyAt = now;
        if (attackHit && Golem(Stat.GainEnduranceChargeIfAttackFreezes) != 0
            && appliedAilments.Any(ailment => ailment.Kind == MonsterElementalAilments.Kind.Freeze))
            GrantMinionChargeLocked(player, g, ChargeType.Endurance, 1, now);
        RefreshSummonDurationOnHit(player, g, target, currentPlayer, now, random);
        CommitMinionHitLocked(player, id, target, hit, damage, now, $"golem {g.Id:x} {a.Id}", stun, g.Monster, g.Own, g);
        MinionItemHitChargesLocked(player, g, target, accepted, critical, a.Attack.Spell, melee, hit.Life == 0, now, random);
        MinionHitChargesLocked(player, g, target, supported.Stats, critical, hit.Life == 0, now, random);
        if (melee)
            MinionBeheadOnStrikeLocked(player, g, a, target, supported.Stats, hit.Life == 0);
        if (critical && g.Definition.Kind == "AnimatedGuardian"
            && RandomRolls.Chance(effects[Stat.ChanceToGainChaoticMightOnCritFor4SecondsPct], 100, random))
        {
            ushort row = BuffRows.Find("old_unholy_might");
            System.Diagnostics.Debug.Assert(row == 2452);
            if (row != 0) AddMinionStatBuff(player, g, GuardianChaoticMight, row, g.Id, GuardianChaoticMight, 4);
        }
        if (g.Definition.Kind == "Spectre" && damage > 0)
        {
            SpectreRoleOnHitLocked(player, g, a, id, target, now);
            SpectreBloodExplosionLocked(player, g, a, id, target, now);
        }
        SpectreShockExplosionLocked(player, g, a, target, to, now);
        if (!target.Dead)
        {
            if (damage > 0)
                ExposureOnHitLocked(target, Golem, mitigated, now, random, null, recordPlayerEvent: false);
            if (damage > 0 && mitigated.MinTotal > 0)
                AlternateAilmentsOnHitLocked(target, mitigated.Scale(damage / mitigated.MinTotal), critical, now,
                    Golem, random, attack: attackHit, source: g.Id);
            HitDebuffsOnHitLocked(target, Golem, a.Attack.Spell, critical, now, AreaRng(player),
                targetWasFullLife, minionAttack: attackHit);
            if (g.Definition.Kind == "AnimatedGuardian")
                StealMonsterChargesOnHitLocked(player, target, now, Golem(Stat.BaseStealPowerFrenzyEnduranceChargesOnHitPct), random, g);
            TemporalChainsOnSuccessfulHitLocked(player, target, now, effects.Stats,
                Golem(Stat.CurseOnHitPctTemporalChains), random, g.Id);
            if (g.Definition.Kind == "AnimatedGuardian")
            {
                TryItemEnfeebleOnHitLocked(player, target, effects.Stats, now, random, g.Id);
                ItemHexesOnHitLocked(player, target, effects.Stats, now, g.Id);
            }
            WitherOnHitLocked(target, Golem, now, random, g.Id);
            if (g.Definition.Kind == VoidSpawnFamily
                && RandomRolls.Chance(GolemStat(g.Own, Stat.VoidSpawnWitheredOnHitChancePct), 100, random))
                ApplyWitherStacksLocked(target, 1, WitherDurationSeconds(
                    GolemStat(g.Own, Stat.VoidSpawnWitheredBaseDurationMs) / 1000d, Golem), Golem, now, source: null, random);
            var blind = BlindHitInput.Capture(Golem).WithWeapon(weaponLocal);
            if (chilled)
                blind = blind with { GlobalChance = ActorScale.Saturate((long)blind.GlobalChance + Golem(Stat.BlindChilledEnemiesOnHitPct)) };
            InflictMonsterBlind(player, id, target, now, blind, a.Attack.Spell, critical,
                AreaRng(player), ownerStats: null);
            // A projectile can retain an ailment profile from before the owner equipped Sidhebreath.
            if (!coldOnly)
            {
                MinionAilmentsLocked(player, g, a, supported.Stats, id, target, critical, now, ailmentFactor,
                    controlledBlaze, recentIgnites, ailmentHit, against, profile is { CheckContact: true } ? contact : null);
                ApplyMinionDecayLocked(player, g, a, id, target, now);
            }
            if (damage > 0 && a.Attack.CorruptedBlood is { } blood && CanInflictAreaCorruptedBlood(target)
                && !RandomRolls.Chance(target.Effects[Stat.AvoidCorruptedBloodPctChance], 100, random))
            {
                double dps = blood.PhysicalPerMinute / 60d
                    + (hitPacket.MinTotal + hitPacket.MaxTotal) * .5 * blood.AverageHitPercentPerMinute / 6000d;
                if (dps > 0)
                    ApplyMonsterCorruptedBloodLocked(player, id, target, a.Skill, blood.Stacks, dps, blood.Seconds, now,
                        KillLootSupport.Read(Golem), sourceId: g.Id);
            }
            MinionTauntOnHitLocked(player, g, a, supported.Stats, id, target, now);
            if (damage > 0)
            {
                int flee = Golem(Stat.GlobalHitCausesMonsterFleePct);
                if (!a.Attack.Spell)
                    flee += Golem(Stat.MainHandHitCausesMonsterFleePct)
                        + (g.Weapon?.LocalSources?.GetValueOrDefault(Stat.LocalHitCausesMonsterFleePct) ?? 0);
                TryFleeFromHitLocked(player, target, from, flee, now);
            }
        }
        if (damage > 0)
        {
            if (critical) MinionWhispersOnCriticalLocked(player, g, now);
            FeedingFrenzyOnHitLocked(player, g, now);
            MinionGrantsNearbyChargesOnHitLocked(player, g, from, now, random);
            MinionMapThornsOnHitLocked(player, g, a, id, target, rolled, critical, now);
        }
        if (target.Hostile && !target.Invulnerable && !a.Attack.Spell && !a.Attack.Secondary
            && effects[Stat.MinimumPhysicalDamageToReflectToSelfOnAttack] is > 0 and var selfDamage
            && effects[Stat.DamageCannotBeReflected] == 0
            && GolemStat(supported.Stats, Stat.DamageCannotBeReflected) == 0
            && GolemStat(g.Player, Stat.MinionsDamageCannotBeReflected) == 0
            && (!critical || effects[Stat.CriticalStrikeDamageCannotBeReflected] == 0
                && GolemStat(supported.Stats, Stat.CriticalStrikeDamageCannotBeReflected) == 0))
        {
            var selfHit = new MonsterAttack(0, 0, 0, DamagePacket.Of(DamageType.Physical, selfDamage, selfDamage))
                { Secondary = true };
            GolemTakeHitLocked(player, g, g.Id, g.Monster, selfHit, now, area: false, reflectedPhysical: true);
        }
        if (critical && GolemCurrent(player, g) && !g.Monster.Dead)
            GolemLoseResourcesOnCritLocked(player, g, now);
        return true;
    }

    static void GolemLoseResourcesOnCritLocked(Player player, GolemState.Golem golem, double now)
    {
        var body = golem.Monster;
        uint lifeLoss = HitResourceLoss(body.Life, body.MaxLife, Math.Max(0, body.Effects[Stat.LosePctOfLifeOnCrit]));
        uint shieldLoss = HitResourceLoss(golem.Shield, golem.MaximumShield, Math.Max(0, body.Effects[Stat.LosePctOfEsOnCrit]));
        if (shieldLoss > 0 && golem.ShieldPool.Spend(shieldLoss)) PublishEnergyShieldLocked(player, golem);
        if (lifeLoss == 0) return;
        body.Life -= lifeLoss;
        if (body.Life == 0) GolemDieLocked(player, golem, now);
        else player.Minions.OutputQueue.Add(new([], null, golem.Id, body, PlayerMinions.OutputKind.Life));
    }

    static ImpaleContact? MinionImpaleContact(SpawnedMonster target, GolemState.Ability ability,
        IReadOnlyDictionary<uint, int> stats, SkillCatalog.Unarmed? weapon, DamagePacket rolled,
        bool critical, bool melee, double now, Random random)
    {
        // A hit can trigger existing stacks even when it cannot store any physical damage.
        double physical = target.Effects.IsImmuneTo(DamageType.Physical) ? 0 : rolled[DamageType.Physical].Min;
        bool existing = target.Impale.Stacks > 0;
        if (physical <= 0 && !existing) return null;
        var attack = ability.Attack;
        ImpaleRules rules = attack.Secondary
            ? WithRingImpaleDuration(ImpaleStats.FromSecondaryHit(stats, ability.Stats), stats)
            : WeaponImpaleRules(stats, Stats, !attack.Spell, ability.Stats, attack.Spell ? null : weapon, critical, melee);
        return existing || rules.Base.Chance > 0 ? new(physical, now, rules, random) : null;
    }

    static void MinionGainsOnHitLocked(Player player, GolemState.Golem minion, LeechSources? sources,
        uint id, SpawnedMonster target, double now, int curseGain)
    {
        if (sources is not null && sources.GainOnHit.EnergyShield > 0 && GolemCurrent(player, minion))
            RecoverMinionShieldLocked(player, minion, sources.GainOnHit.EnergyShield, now);
        if (minion.Monster.Life >= minion.Monster.MaxLife) return;
        long life = MinionLifeOnHit(player, minion, sources, id, target, now, curseGain);
        if (life > 0) RecoverMinionLifeLocked(player, minion, life);
    }

    static long MinionLifeOnHit(Player player, GolemState.Golem minion, LeechSources? sources,
        uint id, SpawnedMonster target, double now, int curseGain)
    {
        if (sources is null) return curseGain;
        long gain = (long)sources.GainOnHit.Life + curseGain;
        if (sources.LifeOnBlindedHit > 0 && Blinded(player, id, now)) gain += sources.LifeOnBlindedHit;
        if (sources.LifeOnBleedingHit > 0 && target.Bleeds.IgnitedAt(now)) gain += sources.LifeOnBleedingHit;
        if (sources.LifeOnIgnitedHit > 0 && target.Ignites.IgnitedAt(now)) gain += sources.LifeOnIgnitedHit;
        if (sources.GainOnCursedAttackHit.Life > 0 && target.HasCurses && target.Curses.HasActive(now))
            gain += sources.GainOnCursedAttackHit.Life;
        if (sources.LifeOnElementalAilmentHit > 0)
            gain += JewelRound5LifeGainOnHitFromAilments(sources.LifeOnElementalAilmentHit, target, now);
        if (sources.LifeOnLeechingHit > 0 && (MinionShieldLeeching(minion, now)
            || MinionLifeLeeches.TryGetValue(minion, out var leech) && leech.Timed.Active(now)))
            gain += sources.LifeOnLeechingHit;
        if (sources.ChanceToGain200LifeOnAttackHit > 0
            && RandomRolls.Chance(sources.ChanceToGain200LifeOnAttackHit, 100, AreaRng(player))) gain += 200;
        return gain;
    }

    static (int Damage, string? Resistance, DamagePacket Mitigated, HitTakenRules Rules) ResolveMinionDamage(
        GolemState.Golem g, GolemState.Ability a, MinionHitProfile? profile, IReadOnlyDictionary<uint, int> summon,
        IReadOnlyDictionary<uint, int> currentPlayer, SpawnedMonster target, double now, DamagePacket rolled,
        bool critical, bool cannotBlockOrSuppress, TargetStateEffects against, int projectileTaken, Random random)
    {
        var effects = g.Monster.Mods.Effects;
        bool attackHit = !a.Attack.Spell && !a.Attack.Secondary;
        var weaponLocal = attackHit ? g.Weapon?.LocalSources : null;
        bool ignoreElemental = g.Shield > 0
            && (GolemStat(g.Player, Stat.MinionHitsIgnoreEnemyElementalResistancesWhileHasEnergyShield) != 0
                || g.Monster.Mods.Effects[Stat.HitsIgnoreEnemyElementalResistancesWhileHasEnergyShield] != 0);
        var resistanceMods = HitResistMods(effects.Stats, a.Stats, weaponLocal);
        resistanceMods = resistanceMods with
        {
            UnconditionalIgnoreElemental = resistanceMods.UnconditionalIgnoreElemental || ignoreElemental,
            IgnoreFire = resistanceMods.IgnoreFire || effects[Stat.HitsIgnoreEnemyFireResistanceWhileYouAreIgnited] != 0
                && g.Monster.Ignites.IgnitedAt(now),
            IgnorePhysicalReductionChance = ActorScale.Saturate((long)resistanceMods.IgnorePhysicalReductionChance
                + GolemStat(currentPlayer, Stat.MinionHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance)),
        };
        const uint inversion = Stat.TreatEnemyResistancesAsNegatedOnElementalDamageHitPctChance;
        int inversionChance = weaponLocal?.GetValueOrDefault(Stat.LocalTreatEnemyResistancesAsNegatedOnElementalDamageHit) > 0
            ? 100 : ActorScale.Saturate((long)effects[inversion] + GolemStat(summon, inversion) + GolemStat(a.Stats, inversion));
        bool invert = inversionChance > 0 && rolled.Components.Any(component =>
                DamageTypes.IsElemental(component.Type) && component.Range.Max > 0)
            && RandomRolls.Chance(inversionChance, 100, random);
        var penetration = profile?.Penetration ?? default;
        if (against.FirePenetration != 0)
            penetration = penetration with { Fire = ActorScale.Saturate((long)penetration.Fire + against.FirePenetration) };
        if (MinionBlockRecent(g.BlockedAt, now))
            penetration = penetration with { Fire = penetration.Fire + effects[Stat.FirePenetrationPctIfYouHaveBlockedRecently] };
        penetration = MinionCursedEnemyPenetration(penetration, target, now,
            GolemStat(g.Player, Stat.MinionsPenetrateElementalResistancesPctVsCursedEnemies));
        int overwhelm = MinionOverwhelmPhysicalPct(effects, a.Stats, currentPlayer, attackHit, weaponLocal);
        int witheredElemental = WitheredElementalHitTaken(target, g.Id, now, effects.Stats);
        return ResolveMonsterHit(target, rolled, critical, attackHit, now, resistanceMods,
            penetration, invert, random, additionalTakenPct: projectileTaken, additionalElementalTakenPct: witheredElemental,
            spell: a.Attack.Spell, overwhelmPhysicalReduction: overwhelm,
            cannotSuppress: cannotBlockOrSuppress || effects[Stat.YourSpellsCannotBeSuppressed] != 0
                || GolemStat(a.Stats, Stat.YourSpellsCannotBeSuppressed) != 0);
    }

    static int MinionOverwhelmPhysicalPct(MonsterModEffects effects, IReadOnlyDictionary<uint, int> skill,
        IReadOnlyDictionary<uint, int> owner, bool attack, IReadOnlyDictionary<uint, int>? weaponLocal) =>
        (int)Math.Clamp((long)effects[Stat.EnemyPhysReductionPctPenaltyVsHit]
            + (weaponLocal?.GetValueOrDefault(Stat.EnemyPhysReductionPctPenaltyVsHit) ?? 0)
            + skill.GetValueOrDefault(Stat.EnemyPhysReductionPctPenaltyVsHit)
            + (attack ? owner.GetValueOrDefault(Stat.MinionsAttacksOverwhelmPctPhysicalDamageReduction) : 0), 0, 100);

    static bool MinionIgnoresPhysicalReduction(DamagePacket hit, MonsterModEffects effects, SpawnedMonster target, double now, Random random,
        IReadOnlyDictionary<uint, int>? skill = null, IReadOnlyDictionary<uint, int>? ownerStats = null)
    {
        double physical = hit[DamageType.Physical].Min;
        if (physical <= 0 || MonsterPhysicalReduction(target, physical, now) <= 0) return false;
        uint chance = Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance;
        int ownerMinionIgnore = ownerStats is not null
            ? GolemStat(ownerStats, Stat.MinionHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance) : 0;
        return effects[Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction] != 0
            || skill?.GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction) > 0
            || RandomRolls.Chance(ActorScale.Saturate((long)effects[chance] + (skill?.GetValueOrDefault(chance) ?? 0) + ownerMinionIgnore), 100, random);
    }

    // A projectile can land after the next attack. Give each use its own roll state and
    // carry it into repeat and splash copies, without changing the reusable ability template.
    sealed class MinionChargeUse
    {
        public bool Hit;
        public readonly SkillCriticalRoll Critical = new(0);
    }
    static readonly RuleTable<GolemState.Ability, MinionChargeUse> MinionChargeUses = new();

    static GolemState.Ability ReserveMinionChargeUse(GolemState.Golem fighter, GolemState.Ability ability)
    {
        var effects = fighter.Monster.Effects;
        if (effects[Stat.AddFrenzyChargeOnSkillHitPct] == 0 && effects[Stat.AddPowerChargeOnCriticalStrikePct] == 0
            && GolemStat(ability.Stats, Stat.AddFrenzyChargeOnSkillHitPct) == 0
            && GolemStat(ability.Stats, Stat.AddPowerChargeOnCriticalStrikePct) == 0)
            return ability;
        var reserved = ability with { };
        if (MinionHitProfiles.TryGetValue(ability, out var profile)) MinionHitProfiles.Add(reserved, profile);
        MinionChargeUses.Add(reserved, new());
        return reserved;
    }

    static void MinionItemHitChargesLocked(Player player, GolemState.Golem fighter, SpawnedMonster target,
        GolemState.Ability accepted, bool critical, bool spell, bool melee, bool killed, double now, Random random)
    {
        if (!target.Hostile) return;
        // The monster's own granted effect can grant charges even without gear.
        // Summon supports are separate and are handled by MinionHitChargesLocked.
        var skill = accepted.Stats;
        if (!HasMinionChargeSources(fighter) && fighter.Definition.Kind != "AnimatedGuardian"
            && fighter.Monster.Effects[Stat.AddPowerChargeOnCriticalStrikePct] == 0
            && fighter.Monster.Effects[Stat.AddPowerChargeOnHitPct] == 0
            && GolemStat(skill, Stat.AddFrenzyChargeOnSkillHitPct) == 0
            && GolemStat(skill, Stat.AddPowerChargeOnSkillHitPct) == 0
            && GolemStat(skill, Stat.AddEnduranceChargeOnSkillHitPct) == 0
            && GolemStat(skill, Stat.AddPowerChargeOnCriticalStrikePct) == 0
            && GolemStat(skill, Stat.ChanceToGainPowerChargeOnRareOrUniqueEnemyHitPct) == 0) return;
        var body = fighter.Monster;
        var effects = body.Effects;
        MinionChargeUses.TryGetValue(accepted, out var use);
        bool primary = use?.Hit != true;
        if (use is not null) use.Hit = true;
        var hit = new ChargeEvent.Hit(critical, spell, melee, target.Rarity, Killed: killed, Skill: skill.GetValueOrDefault, Primary: primary,
            Frozen: target.FrozenAtDeath ?? target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0,
            Bleeding: target.Bleeds.DiedBurning || target.Bleeds.BurningAt(now),
            Marked: target.MarkCastersAtDeath?.Contains(fighter.Id) ?? (target.HasCurses && target.Curses.HasMark(fighter.Id, now)),
            SelfBleeding: body.Bleeds.BurningAt(now), SelfPoisoned: body.Poisons.Stacks(now) > 0)
        {
            CriticalUse = use?.Critical,
            NoArmour = effects[Stat.EnduranceChargeOnHitPctVsNoArmour] != 0
                && HasNoArmour(target, now),
            NoEvasion = effects[Stat.FrenzyChargeOnHitPctVsNoEvasionRating] != 0
                && HasNoEvasion(target, now),
            Ignited = target.Ignites.Burning || target.Ignites.DiedBurning || target.Ignites.IgnitedAt(now),
            Chilled = target.ChilledAtDeath ?? target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
            Shocked = target.ShockedAtDeath ?? target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0,
            Cursed = target.CursedAtDeath || (target.HasCurses && target.Curses.HasActive(now)),
            WitherStacks = target.Life == 0 ? target.WitherStacksAtDeath : ReadWithered(target, now).Count,
            Taunted = target.TauntedAtDeath || target.TauntedUntil > now,
        };
        ApplyMinionItemCharges(player, fighter, hit, MinionWeaponProfile(player, fighter), now, random);
    }

    internal static void MinionHitChargesLocked(Player owner, GolemState.Golem fighter, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> skillStats, bool critical, bool killed, double now, Random random)
    {
        // GolemModifiers already folded these supports into the body. A second
        // support roll would bypass the per-action cap or grant two charges.
        int SupportChance(uint stat) =>
            stat is Stat.AddPowerChargeOnCriticalStrikePct or Stat.ChanceToGainFrenzyChargeOnKillingFrozenEnemyPct
                && GolemStat(fighter.Own, stat) != 0 ? 0 : GolemStat(skillStats, stat);

        if (!ItemEffectRules.Enabled)
        {
            if (critical && RandomRolls.Chance(SupportChance(Stat.AddPowerChargeOnCriticalStrikePct), 100, random))
                GrantMinionChargeLocked(owner, fighter, ChargeType.Power, 1, now);
        }
        else
        {
            ChargeEvent.Hit? hit = null;
            foreach (var rule in ItemEffectRules.For(owner).MinionHitCharges)
            {
                int chance = SupportChance(rule.Stat);
                if (chance <= 0) continue;
                hit ??= new(critical, false, null, target.Rarity);
                if (rule.When(hit, default) && RandomRolls.Chance(chance, 100, random))
                    GrantMinionChargeLocked(owner, fighter, rule.Type!.Value, 1, now);
            }
        }
        if (!killed) return;
        if (!ItemEffectRules.Enabled)
        {
            if (target.Ailments.FrozenAtDeath(now)
                && RandomRolls.Chance(SupportChance(Stat.ChanceToGainFrenzyChargeOnKillingFrozenEnemyPct), 100, random))
                GrantMinionChargeLocked(owner, fighter, ChargeType.Frenzy, 1, now);
            return;
        }

        ChargeEvent.Kill? kill = null;
        foreach (var rule in ItemEffectRules.For(owner).MinionKillCharges)
        {
            int chance = SupportChance(rule.Stat);
            if (chance <= 0) continue;
            kill ??= new(target.Rarity, target.Ailments.FrozenAtDeath(now), target.Poisons.StacksAtDeath(now));
            if (rule.When(kill, default) && RandomRolls.Chance(chance, 100, random))
                GrantMinionChargeLocked(owner, fighter, rule.Type!.Value, 1, now);
        }
    }

    static bool MinionHasTargetCritical(IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int> skill,
        TargetStateContext context)
    {
        bool Has(uint key) => GolemStat(stats, key) != 0 || GolemStat(skill, key) != 0;
        return TargetStateModifiers.HasAnyCriticalModifier(stats, skill, context.Spell, context.Melee, includeFullLifeIncrease: true)
            || Has(Stat.CriticalStrikeMultiplierPlusVsStunnedEnemies) || Has(Stat.CriticalStrikeMultiplierPlusVsBurningEnemies)
            || Has(Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesOnLowLife)
            || Has(Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesNotOnLowLife);
    }

    static AllyContact MinionDamageAtContact(Player player, GolemState.Golem g, GolemState.Ability a,
        MinionHitProfile profile, SpawnedMonster target, double now, int frenzy)
    {
        var effects = g.Monster.Mods.Effects;
        var weaponLocal = profile.TargetContext.Attack ? g.Weapon?.LocalSources : null;
        var context = profile.TargetContext;
        int Get(uint key) => key switch
        {
            Stat.MainHandWeaponType => WeaponTypeStats.Of(g.Weapon?.ItemClass),
            Stat.CurrentFrenzyCharges => frenzy,
            _ => ActorScale.Saturate((long)effects[key] + GolemStat(a.Stats, key)),
        };
        bool claw = context.Attack && WeaponIdentity.CountsAs(g.Weapon?.ItemClass, weaponLocal, "Claw");
        return AllyContactDamage(player, g.Monster, target, now, effects.Stats, weaponLocal, Get,
            context.Attack, context.Melee, claw, context.EffectId);
    }

    // Evaluate the attacker's own stats against the target before the hit changes its life or ailments.
    static TargetStateEffects MinionContactEffects(Player player, GolemState.Golem g, GolemState.Ability a,
        MinionHitProfile? profile, uint id, SpawnedMonster target, double now, bool projectile)
    {
        var stats = g.Monster.Effects.Stats;
        int Sum(uint key) => ActorScale.Saturate((long)GolemStat(stats, key) + GolemStat(a.Stats, key));
        var context = profile?.TargetContext ?? new(Spell: a.Attack.Spell, Secondary: a.Attack.Secondary, Melee: MinionMelee(player, a));
        int blind = Sum(Stat.CriticalStrikeChancePlusPctVsBlindedEnemies);
        int poison = Sum(Stat.CriticalStrikeChancePlusPctVsPoisonedEnemies);
        TargetStateEffects result = default;
        if ((profile?.CheckTarget ?? MinionHasTargetCritical(stats, a.Stats, context)) || MaimCriticalChanceMore(target, now) != 0)
        {
            var state = AllyTargetSnapshot(player, g.Monster, target, now, projectile) with
            {
                // The existing abyssal profile and pierced-arrow alternative already include their increases.
                Abyssal = false,
                Blinded = Blinded(player, id, now),
                OnConsecratedGround = EnemyOnConsecratedGround(player, id),
            };
            result = TargetStateModifiers.Evaluate(in state, context, stats, a.Stats,
                context.Attack ? g.Weapon?.LocalSources : null);
            if (state.Chilled)
                result = result with { IgniteIncreased = ActorScale.Saturate((long)result.IgniteIncreased + Sum(Stat.IgniteDamagePlusPctVsChilledEnemies)) };
        }
        else result = result with { CritChanceMoreFactor = 1 };
        long increase = result.CritChanceIncreased;
        if (blind != 0 && Blinded(player, id, now)) increase += blind;
        if (poison != 0 && target.Poisons.Stacks(now) > 0) increase += poison;
        return result with { CritChanceIncreased = increase };
    }

    // GolemModifiers strips the minion_ prefix from minion_cannot_crit.
    static readonly uint MinionCritProhibition = Stat.Of("cannot_crit");

    static bool GolemCannotCrit(GolemState.Ability ability, MonsterModSet mods) =>
        mods.Effects[MinionCritProhibition] != 0 || CriticalProhibitedBy(mods.Effects.Stats,
            attack: !ability.Attack.Spell && !ability.Attack.Secondary, ability.Stats);

    public static int GolemCriticalChance(GolemState.Ability ability, MonsterModSet mods, int additionalIncrease = 0)
    {
        if (GolemCannotCrit(ability, mods)) return 0;
        return GolemCriticalChanceCore(ability, mods, additionalIncrease);
    }

    static int GolemCriticalChanceCore(GolemState.Ability ability, MonsterModSet mods, int additionalIncrease, int additionalBaseChance = 0,
        double more = 1)
    {
        if (!ability.Attack.Spell && !ability.Attack.Secondary
            && mods.Effects[Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance] != 0)
            return (int)Math.Clamp((long)ability.Crit + additionalBaseChance, 0, 10_000);
        long increased = additionalIncrease;
        var hand = MinionHitProfiles.TryGetValue(ability, out var hit) ? hit.Hand : default;
        if (!ability.Attack.Spell && !ability.Attack.Secondary)
            increased += AttackBaseCriticalStrike.IncreasedSum(hand, key => mods.Effects[key]);
        else
        {
            increased += mods.Effects[Stat.CriticalStrikeChancePlusPct];
            if (ability.Attack.Spell && !ability.Attack.Secondary) increased += mods.Effects[Stat.SpellCriticalStrikeChancePlusPct];
            if (hand.Shield) increased += mods.Effects[Stat.CriticalStrikeChanceWhileWieldingShieldPlusPct];
            if (hand.Staff) increased += mods.Effects[Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingStaff];
            if (hand.Bow) increased += mods.Effects[Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingBow];
        }
        double baseChance = ability.Crit + (double)mods.Effects[WakenedFuryChance] + mods.Effects[Stat.AdditionalBaseCriticalStrikeChance] + additionalBaseChance;
        double chance = baseChance * Math.Max(0, 100L + increased) / 100.0;
        chance = chance * Math.Max(0L, 100L + mods.Effects[CriticalChanceFinal.ControlledDestruction]) / 100.0;
        return (int)Math.Clamp(chance * more, 0, 10_000);
    }

    public static DamagePacket GolemRollHit(DamagePacket damage, MonsterModEffects effects, bool spell, Random random) =>
        GolemRollHit(damage, effects, spell, random, fullLife: false, tripleDamage: false);

    static DamagePacket GolemRollHit(DamagePacket damage, MonsterModEffects effects, bool spell, Random random,
        bool fullLife, bool tripleDamage, int extraDoubleDamage = 0, IReadOnlyDictionary<uint, int>? weaponLocal = null,
        IReadOnlyDictionary<uint, int>? skill = null, bool critical = false, bool chilled = false, bool area = false,
        bool elementalSkill = false)
    {
        // Bleeding and High-Impact Mine are already included in extraDoubleDamage at contact.
        int Skill(uint key)
        {
            int value = skill?.GetValueOrDefault(key) ?? 0;
            return key switch
            {
                Stat.ChanceToDealDoubleDamagePct => ActorScale.Saturate((long)value + extraDoubleDamage
                    + (fullLife ? effects[Stat.ChanceToDealDoubleDamageWhileOnFullLifePct] : 0)
                    + (chilled && weaponLocal?.GetValueOrDefault(Stat.LocalDoubleDamageToChilledEnemies) > 0 ? 100 : 0)),
                Stat.AlwaysDealDoubleDamage or Stat.ChanceToDealDoubleDamagePctPer10Intelligence =>
                    ActorScale.Saturate((long)value + effects[key]),
                _ => value,
            };
        }
        var modifiers = HitRollModifiers.From(name => effects[name])
            .ForSkill(Skill, spell, intelligence: effects[Stat.Intelligence], elementalSkill: elementalSkill, area: area)
            .ForWeapon(weaponLocal).ForCriticalStrike(critical, effects.Stats, skill);
        if (tripleDamage) modifiers = modifiers with { TripleDamageChance = 100 };
        var rolled = modifiers.RollBeforeCritical(damage, random, 0, out var luck);
        rolled = modifiers.CompleteCriticalMultiplier(rolled, random, critical, 0, luck);
        return HitRollModifiers.ApplyStrikeDamage(rolled, critical, effects.Stats);
    }

    static long MinionCriticalMultiplier(GolemState.Ability ability, GolemState.Golem golem)
    {
        var hand = MinionHitProfiles.TryGetValue(ability, out var hit) ? hit.Hand : default;
        var effects = golem.Monster.Mods.Effects;
        int Get(uint key) => effects[key];
        long bonus = hand.Bow ? Get(Stat.GlobalCriticalStrikeMultiplierPlusWhileHoldingBow)
            : hand.Staff ? Get(Stat.GlobalCriticalStrikeMultiplierPlusWhileHoldingStaff) : 0;
        if (ability.Attack.Secondary) return bonus;
        if (ability.Attack.Spell)
            return bonus + Get(Stat.BaseSpellCriticalStrikeMultiplierPlus) + Get(Stat.SpellCriticalStrikeMultiplierPlus);
        bonus += Get(Stat.AttackCriticalStrikeMultiplierPlus) + AttackFamilyCriticalMultiplier(hand, Get);
        if (hand.DualWield) bonus += Get(Stat.CriticalStrikeMultiplierWhileDualWieldingPlus);
        if (hand.Melee) bonus += Get(Stat.Of("melee_critical_strike_multiplier_+"));
        if (hand.OneHandMelee) bonus += Get(Stat.OneHandedMeleeCriticalStrikeMultiplierPlus);
        if (hand.TwoHandMelee) bonus += Get(Stat.TwoHandedMeleeCriticalStrikeMultiplierPlus);
        if (hand.Claw || hand.Dagger) bonus += Get(Stat.CriticalStrikeMultiplierPlusPctWithClawsDaggers);
        if (hand.Bow) bonus += Get(Stat.BowCriticalStrikeMultiplierPlus);
        if (hand.Staff) bonus += Get(Stat.StaffCriticalStrikeMultiplierPlus);
        if (golem.Weapon is { Melee: true }) bonus += Get(Stat.MeleeWeaponCriticalStrikeMultiplierPlus);
        return bonus;
    }

    static double GolemBlockCriticalMultiplier(Player player, GolemState.Golem golem, double now)
    {
        int perBlock = golem.Monster.Effects[Stat.CriticalStrikeMultiplierPlusPer1PctBlockChance];
        return perBlock == 0 ? 0 : (double)perBlock * GolemBlockChance(player, golem, spell: false,
            protective: ActiveMinionLink(player, golem, now)?.EffectId == "ProtectiveLink", now);
    }

    /// <summary><paramref name="additionalChance"/>: flat chance in hundredths added after the increases (the target's Brittle).</summary>
    public static bool GolemCriticalStrike(GolemState.Ability ability, MonsterModSet mods, int roll, int additionalIncrease = 0,
        int additionalChance = 0, int additionalBaseChance = 0) =>
        !GolemCannotCrit(ability, mods) && (mods.Effects[Stat.AlwaysCrit] != 0
            || roll < GolemCriticalChanceCore(ability, mods, additionalIncrease, additionalBaseChance) + additionalChance);

    static void ReleaseSpectreWildStrike(Player player, GolemState.Golem g, GolemState.Ability a,
        uint primaryId, SpawnedMonster primary, (int X, int Y) from, double now, DamageType element)
    {
        var session = ProjectilesFor(player);
        var source = session.ActorKey(g.Id, g.Monster);
        var exclude = session.ActorKey(primaryId, primary);
        var at = primary.Walk.Position(now);
        var origin = ProjectileSession.Vector(at);
        var direction = (origin - ProjectileSession.Vector(from)).Unit;
        var stats = g.Monster.Mods.Effects;
        int Get(uint key) => GolemStat(a.Stats, key) + stats[key];
        var offense = new ObjectProjectileOffense(a.Id, (s, contact) =>
        {
            if (contact.Target == exclude || !player.Area.Monsters.TryGetValue(contact.Target.Id, out var target))
                return ProjectileHitResult.Miss;
            double hitAt = Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            bool hit = ResolveGolemHitLocked(player, g, a, contact.Target.Id, target, hitAt, contact.Multiplier,
                projectile: element == DamageType.Cold, fireOnlySplash: false, out bool blocked, wildElement: element, wildFollowUp: true);
            if (hit || blocked) s.Enqueue(() => PublishMinionOutcomes(player));
            return hit || blocked ? ProjectileHitResult.Hit : ProjectileHitResult.Miss;
        }) { Quiet = true };
        double range = SystemSettings.Default.ProjectileMaximumRangeCells;
        var profile = GatewayProjectileDefaults.Create(WildStrikeColdWave, Get, 80, arrows: false) with { Range = range, Chain = 0 };
        var use = new ProjectileUse(profile, source, source, 1, origin, origin + direction * range) { Payload = offense };
        if (element == DamageType.Lightning)
            ReleaseWildStrikeArc(session, use, exclude, Get(Stat.NumberOfChains) + Get(Stat.AdditionalBeamOnlyChains),
                45 * Math.Max(0, 1 + Get(Stat.ChainingRangePlusPct) / 100d));
        else if (element == DamageType.Fire)
        {
            double radius = SkillArea.Radius(24, key => Get(key)
                + (key == SkillArea.BaseIncreased ? Get(Stat.WildStrikeRadiusPlusPct) : 0), spell: false);
            ShowReservationArtLocked(player, at, "Metadata/Effects/Spells/elemental_strike/fire/fire_explode.ao", (float)(radius / 24), .6);
            session.Runtime.Impact(use, origin, new("WildStrikeFire", radius));
        }
        else if (SkillsFor(player).Projectile(WildStrikeColdWave) is { } wave)
        {
            double speed = ProjectileSpeed.CellsPerSecond(wave.Speed, key => stats[key], key => GolemStat(a.Stats, key));
            var cold = GatewayProjectileModifiers.Resolve(profile with { Speed = speed, Pierce = -1,
                SpreadRadians = Math.PI * Get(Stat.FixedProjectileSpread) / 180,
                Count = Math.Max(1, Get(Stat.BaseNumberOfProjectiles) + GolemStat(a.Stats, Stat.NumberOfAdditionalProjectiles)) },
                key => stats[key], attack: true, arrows: false);
            session.ReleaseNow(use with { Profile = cold });
        }
    }

    static void PlaceSpectreFireGround(Player player, GolemState.Golem fighter, GolemState.Ability ability,
        MonsterGroundSpec ground, ProjectileEvent end)
    {
        var effects = fighter.Monster.Effects;
        int Effect(uint key) => effects[key];
        int Own(uint key) => GolemStat(ability.Stats, key);
        if (DamageStats.ProhibitedOverTime(DamageType.Fire, Effect)
            || DamageStats.ProhibitedOverTime(DamageType.Fire, Own)) return;
        int perMinute = Own(Stat.BaseFireDamageToDealPerMinute);
        if (perMinute <= 0) return;
        double now = end.At / (double)ProjectileRuntime.QuantaPerSecond;
        double seconds = SkillDurationModifiers.Seconds((int)Math.Round(ground.Seconds * 1000), Effect, Own);
        var (_, unitDps, increase) = MinionHazardDamage(player, fighter, now,
            perMinute / 60d, area: true);
        bool spell = ability.Attack.Spell;
        double damageIncrease = (double)increase + Effect(Stat.DamageOverTimePlusPct) + Effect(Stat.FireDamagePlusPct)
            + Effect(Stat.BurnDamagePlusPct) + Effect(Stat.FireDamageOverTimePlusPct)
            + (spell ? Effect(Stat.DamageOverTimePlusPctWithSpells) : 0);
        double dps = unitDps * Math.Max(0, 1 + damageIncrease / 100d)
            * Math.Max(0, 1 + ((double)Effect(Stat.DotMultiplierPlus) + Effect(Stat.FireDotMultiplierPlus)
                + (spell ? Effect(Stat.DamageOverTimeMultiplierPlusWithSpells) : 0)) / 100d)
            * Math.Max(0, 1 + Effect(Stat.SupportBurningDamagePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Effect(Stat.SupportEfficacyDamageOverTimePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Effect(Stat.SupportRapidDecayDamageOverTimePlusPctFinal) / 100d)
            * DoedreSewers.MinionDamageFactor(player) * MapMinionDamageFactor(player);
        ProjectilesFor(player).PlaceDamageGround(end.Position, ground.Radius, seconds, DamageType.Fire, dps,
            end.At, ground.ArtVariation, loot: KillLootSupport.Read(SupportedSkill(player, fighter.Source).Stats));
    }

    static void GolemLaunch(Player player, GolemState.Golem g,
        GolemState.Ability a, (int X, int Y) aim, double now, bool nova = false, (int X, int Y)? releaseFrom = null)
    {
        if (a.Projectile is not { } p) return;
        int closePenalty = Math.Clamp(GolemStat(a.Stats, Stat.MonsterReversePointBlankDamageMinusPctAtMinimumRange), 0, 100);
        bool nativeNova = nova;
        nova |= !p.Lobbed && (GolemStat(a.Stats, Stat.ProjectilesNova) != 0
            || GolemStat(g.Own, Stat.ProjectilesNova) != 0);
        var session = ProjectilesFor(player);
        var caster = ProjectileSession.Vector(g.Monster.Walk.Position(now));
        var from = releaseFrom is { } origin ? ProjectileSession.Vector(origin) : caster;
        var to = nova ? from + new ProjectileVector(1, 0) : ProjectileSession.Vector(aim);
        if (!nova && releaseFrom is null && GolemStat(a.Stats, Stat.ProjectileUsesContactPosition) != 0
            && a.Attack.Release is { Point: { } point } release)
        {
            var toward = (to - from).Unit;
            double facing = release.FacesAway ? -1 : 1;
            double forward = Math.Min(point.ForwardCells * facing, (to - from).Length / 2);
            var offset = toward * forward
                - new ProjectileVector(toward.Y, -toward.X) * (point.X * facing / WorldUnits.PerCell);
            from += offset;
            if (GolemStat(a.Stats, Stat.MaintainProjectileDirectionWhenUsingContactPosition) != 0) to += offset;
        }
        double distance = Math.Max(1, (to - from).Length);
        var owner = session.ActorKey(g.Id, g.Monster);
        var mods = g.Monster.Mods.Effects;
        int SpeedStat(uint name) => GolemStat(a.Stats, name)
            + (name == Stat.SupportSlowerProjectilesProjectileSpeedPlusPctFinal ? mods[name] : 0);
        double speed = ProjectileSpeed.CellsPerSecond(p.Speed,
            key => key == Stat.ProjectileSpeedPlusPct ? mods[Stat.ProjectileSpeedPlusPct] + mods[Stat.BaseProjectileSpeedPlusPct] : 0, SpeedStat);
        double maxRange = p.Lobbed ? distance : Math.Max(SystemSettings.Default.ProjectileMaximumRangeCells, distance + 10);
        bool spectreFireball = g.Definition.Kind == "Spectre" && a.Effect is >= 35 and <= 40;
        bool astralImpact = a.Effect == AstralProjectileImpact;
        bool arrows = !a.Attack.Spell && g.Weapon is { Bow: true } && GolemStat(a.Stats, Stat.SkillCanFireArrows) != 0;
        var profile = GatewayProjectileDefaults.Create(p.Metadata, k => mods[k], speed, arrows) with
        {
            Radius = p.CollisionRadius,
            Range = maxRange,
            Lobbed = p.Lobbed,
            Count = nativeNova ? 14 : Math.Max(1, p.Count),
            SpreadRadians = nova ? Math.Tau : p.SpreadRadians,
            DirectDamage = !p.Lobbed,
            Pierce = a.Effect == 2378 || GolemStat(a.Stats, Stat.AlwaysPierce) != 0 ? -1 : 0,
            StopOnEnemy = astralImpact || SpectreExplosiveArrow(a.Effect),
            ContactArea = astralImpact ? new("astral projectile impact", a.Radius)
                : a.Effect == ElementalHitCloneShot ? ElementalHitBurst(a.Radius) : null,
            EndArea = p.Lobbed ? new("golem mortar", a.Radius)
                : spectreFireball ? new("spectre fireball explosion", a.Radius) : null,
            EndAreaReasons = p.Lobbed ? new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing, ProjectileEndReason.Terrain } : null,
        };
        // The profile already contains the native skill's quantity; the minion's own modifiers add to it once,
        // including ProjectileNumberOfTargetsToPierce / ProjectileBaseNumberOfTargetsToPierce inside Resolve.
        int Modifier(uint key) => key switch
        {
            Stat.MainHandWeaponType when g.Weapon is { Bow: true } => WeaponTypeStats.Bow,
            Stat.MainHandWeaponType when g.Weapon is { WieldingWand: true } => WeaponTypeStats.Of("Wand"),
            Stat.SkillCanFireArrows or Stat.SkillCanFireWandProjectiles => GolemStat(a.Stats, key),
            Stat.ProjectileSpeedVariationPlusPct => mods[key] + GolemStat(a.Stats, key),
            Stat.ProjectilesFork => mods[key] != 0 || GolemStat(a.Stats, key) != 0 ? 1 : 0,
            _ => mods[key],
        };
        profile = GatewayProjectileModifiers.Resolve(profile, Modifier, attack: !a.Attack.Spell,
            arrows: arrows,
            skillPierce: Math.Max(GolemStat(a.Stats, Stat.ProjectileNumberOfTargetsToPierce),
                GolemStat(a.Stats, Stat.ProjectileBaseNumberOfTargetsToPierce)));
        // GuardianFire spectres' MonsterMultiFireball/SplitFireball/LesserMultiFireball use the plain 'fireball'
        // active skill, whose multiple bolts fan via the client's native volley instead of AimSpreadDistance=40.
        // Preserve nova and Volley Support parallel origins by routing through NativeVolley(profile, Modifier).
        if (!nova && a.Effect is 35 or 36 or 37 or 38 or 39 or 40)
        {
            profile = NativeVolley(profile, Modifier);
            if (profile.NativeVolley is not null) profile = profile with { AimSpreadDistance = 0 };
        }
        if (!nova && !p.Lobbed && mods[Stat.SupportParallelProjectileNumberOfPointsPerSide] is > 0 and var points)
        {
            int x = Math.Max(mods[Stat.VirtualAdditionalProjectilesFireParallelXDist],
                Math.Max(mods[Stat.VolleyAdditionalProjectilesFireParallelXDist], mods[Stat.GreaterVolleyAdditionalProjectilesFireParallelXDist]));
            const double unitsPerCell = 10.869565;
            profile = profile with { ParallelOrigins = new(points, x / unitsPerCell,
                mods[Stat.AdditionalProjectilesFireParallelYDist] / unitsPerCell) };
        }
        if (MonsterBallLightningArt(a.Effect) is not null)
        {
            profile = BallLightningPulses("BallLightning", profile, key => GolemStat(a.Stats, key));
            if (profile.Pulse is { } pulse) profile = profile with { Pulse = pulse with { Radius = a.Radius } };
        }
        if (a.Effect == SpectreSlaveNet)
            profile = profile with { Range = distance, DirectDamage = false, EndArea = null };
        if (a.Effect == SpectreDockhandIceShot)
        {
            int SkillStat(uint key) => GolemStat(a.Stats, key) + mods[key];
            var template = GatewayProjectileSkillProfiles.Resolve("IceShot", p.Metadata, SkillStat, speed, attack: true, arrows: true);
            if (template.ContactArea is { } cone)
                profile = profile with { ContactArea = cone with { RequiresEnemyHit = true } };
        }
        if (a.Effect == SpectreTornadoShot)
            profile = MonsterTornadoShot(profile, distance, GolemStat(a.Stats, Stat.TornadoShotNumOfSecondaryProjectiles));
        if (a.Effect == CannibalCremation) profile = profile with { Count = 1, CannotReturn = true };
        if (a.Effect == 5123 && profile.Lobbed)
            profile = profile with { GroundChains = Math.Clamp(GolemStat(a.Stats, Stat.NumberOfChains), 0, 32) };
        if (a.Effect == 16)
            profile = profile with
            {
                EndArea = new("fireball-explosion", a.Radius),
                EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Enemy, ProjectileEndReason.Terrain },
            };
        if (a.Effect == SpectreHydraForkArrow) profile = HydraForkArrow(profile, distance);
        if (a.Effect == SpectreSpectralThrow)
        {
            double deceleration = ToruulDeceleration(GolemStat(a.Stats, Stat.SpectralThrowDecelerationOverride));
            int repeatMs = GolemStat(a.Stats, Stat.SpectralThrowForgetHitListTimeOverride);
            profile = profile with
            {
                Legs = _ => new SpectralThrowLegs(speed, deceleration, returnAtWall: true),
                LegLeash = SpectralThrowLegs.Leash(speed, deceleration),
                Pierce = -1,
                Returns = true,
                ReturnSpeedMultiplier = SpectralThrowLegs.ReturnSpeedMultiplier,
                HitRule = repeatMs > 0
                    ? new(ProjectileHitScope.Emission, ProjectileRepeat.Window, ProjectileRuntime.Time(repeatMs / 1000d))
                    : new(ProjectileHitScope.Projectile),
            };
            System.Diagnostics.Debug.Assert(profile.LegLeash > 0 && !profile.Lobbed);
        }
        bool canReturn = !profile.CannotReturn && (profile.Returns || profile.ReturnChancePercent > 0);
        double returnMore = canReturn ? ProjectileReturn.DamageMore(name => mods[name] + GolemStat(a.Stats, name)) : 1;
        IReadOnlyList<ProjectileVector>? landings = null;
        double[]? projectileSpeeds = null;
        double magmaMore = 1;
        if (a.Effect == CannibalMoltenStrike && releaseFrom is not null)
        {
            int Get(uint name) => GolemStat(a.Stats, name) + mods[name];
            int radiusPct = SkillArea.RadiusPercent(Get, spell: false);
            var (min, max) = MoltenStrikeGeometry.DistanceBounds(radiusPct,
                Get(Stat.ProjectileSpeedPlusPct) + Get(Stat.BaseProjectileSpeedPlusPct), Get(Stat.ChainingRangePlusPct));
            double radius = SkillArea.Radius(MoltenStrikeGeometry.BaseExplosionRadius, Get, spell: false);
            double clipSeconds = (SkillsFor(player).Clips(p.Metadata)?.Flight?.Ms ?? 633) / 1000d;
            double speedScale = Math.Max(.01, 1 + Get(Stat.BaseProjectileSpeedPlusPct) / 100d);
            int animation = MoltenStrikeGeometry.EffectiveAnimationSpeedPct(Get(Stat.MoltenStrikeProjectileAnimationSpeedPlusPct), p.Count);
            var targets = new ProjectileVector[profile.Count];
            projectileSpeeds = new double[profile.Count];
            for (int i = 0; i < targets.Length; i++)
                (targets[i], projectileSpeeds[i]) = MoltenStrikeGeometry.SampleBall(from, from - caster, min, max,
                    clipSeconds / speedScale, animation, AreaRng(player));
            landings = targets;
            to = targets[0];
            distance = (to - from).Length;
            profile = profile with
            {
                Range = max, EndArea = new("molten-strike", radius),
                CannotChain = true, CannotPierce = true, CannotFork = true, CannotSplit = true, CannotReturn = true,
            };
            canReturn = false;
            magmaMore = Math.Max(0, 1 + Get(Stat.ActiveSkillProjectileDamagePlusPctFinal) / 100d);
            System.Diagnostics.Debug.Assert(landings.Count == projectileSpeeds.Length && distance > 0);
        }
        if (p.Lobbed && (SpectreShoulderMortar(a.Effect) || a.Effect is SpectreSpiderMortar or SpectreTarMortar) && GolemStat(a.Stats, Stat.ProjectileSpreadRadius) is > 0 and var scatter)
        {
            var random = AreaRng(player);
            var targets = new ProjectileVector[profile.Count];
            for (int i = 0; i < targets.Length; i++)
            {
                double theta = random.NextDouble() * Math.PI * 2;
                double radius = scatter * Math.Sqrt(random.NextDouble());
                targets[i] = to + new ProjectileVector(radius * Math.Cos(theta), radius * Math.Sin(theta));
            }
            landings = targets;
        }
        if (p is { SpellMortarRow: > 0, Lobbed: true } && GolemStat(a.Stats, Stat.MonsterMortarNumberOfForks) is > 0 and var forks)
        {
            int length = GolemStat(a.Stats, Stat.MortarProjectileDistanceOverride);
            ushort sequence = (ushort)g.Monster.ActionGeneration;
            from = new(Math.Floor(from.X + .5), Math.Floor(from.Y + .5));
            var targets = new ProjectileVector[profile.Count];
            for (int i = 0; i < targets.Length; i++)
                targets[i] = MonsterMortarTarget(caster, from, to, p.MinimumRange, p.SpreadRadius, sequence, g.Id, i, length);
            landings = targets;
            profile = MortarForks(profile, forks, caster, p.MinimumRange, p.SpreadRadius, length, sequence, g.Id);
        }
        bool summonsOnLanding = g.Definition.Kind == "Spectre" && a.Effect == SpectreSpiderMortar;
        if (summonsOnLanding) profile = profile with { DirectDamage = false, EndArea = null };
        bool spiral = p.SpiralAngle != 0 && profile.Count > 1 && !nova;
        double flightCells = p.Lobbed ? distance : nova || spiral ? maxRange : distance;
        double flightSeconds = flightCells / profile.Speed;
        if (a.Effect == SpectreSpark)
        {
            int Own(uint key) => GolemStat(a.Stats, key);
            flightSeconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => mods[key], Own);
            profile = SparkFlight(profile, (ushort)g.Monster.ActionGeneration, g.Id, flightSeconds,
                Own(Stat.SparkRandomDurationPct)) with
            {
                HitRule = new(ProjectileHitScope.Emission, ProjectileRepeat.Window, ProjectileRuntime.Time(.66)),
            };
        }
        var presentation = MonsterProjectilePresentation(SkillsFor(player).Clips(p.Metadata), flightSeconds);
        if (a.Attack.Release?.Point is { } launch)
            presentation = (presentation ?? new ProjectilePresentation()) with { LaunchHeight = launch.HeightSteps };
        var offense = new ObjectProjectileOffense(a.Id, (s, contact) =>
        {
            if (!CurrentGameWork || player.Area.Monsters.GetValueOrDefault(contact.Target.Id) is not { Hostile: true } victim) return ProjectileHitResult.Miss;
            if (astralImpact && !contact.IsArea) return ProjectileHitResult.Blocked;
            double at = Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            double more = magmaMore * contact.Multiplier * (contact.Phase > 0 ? returnMore : 1)
                * HostileProjectileOffense.CloseRangeFactor(closePenalty, contact.Projectile.Distance);
            if (!a.Attack.Spell && mods[Stat.PlayerFarShot] != 0)
                more *= WardBreakEffects.FarShot(contact.Projectile.Distance);
            bool hit = ResolveGolemHitLocked(player, g, a, contact.Target.Id, victim, at, more, releaseFrom is not null || !contact.IsArea,
                fireOnlySplash: false, out bool blocked,
                projectileDistance: contact.IsArea ? null : contact.Projectile.Distance,
                projectileAddedFire: ProjectileSession.FlameWallAddedFire(contact.Projectile),
                piercedTarget: !contact.IsArea && contact.PiercesTarget);
            if (hit)
                ProjectileSession.ApplyFlameWallBurn(contact, victim, player.Area);
            if (hit || blocked) s.Enqueue(() => PublishMinionOutcomes(player));
            return hit || blocked ? ProjectileHitResult.Hit : ProjectileHitResult.Miss;
        })
        {
            Quiet = true, Presentation = presentation,
            OnLanding = summonsOnLanding ? at => QueueSpectreChildrenLocked(player, g, a.Effect, at) : null,
        };
        if (a.Effect == SpectreTarMortar && GroundKindOf("Tar") is { ArtCells: > 0 } tar)
        {
            int Own(uint key) => GolemStat(a.Stats, key);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => mods[key], Own);
            var stats = MergeSkillStats(g.Monster.Effects.Stats, a.Stats);
            offense = offense with
            {
                OnLanding = cell =>
                {
                    if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
                    PlaceTarGroundLocked(player, stats, AreaTime(player), (int)Math.Round(tar.ArtCells), (int)Math.Round(seconds * 1000),
                        BlockTarSlowMovementPct, cell, g.Id);
                    session.Enqueue(() => PublishMinionOutcomes(player));
                },
            };
        }
        else if (SpectreExplosiveArrow(a.Effect))
        {
            int Own(uint key) => GolemStat(a.Stats, key);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => mods[key], Own);
            double areaScale = SkillArea.Modifier(key => mods[key] + Own(key), spell: false);
            double perArrow = Own(Stat.FuseArrowExplosionRadiusPlusPerFuseArrowOrb);
            ObjectProjectileOffense Blast(int count) => new(a.Id, (s, contact) =>
            {
                if (!player.Area.Monsters.TryGetValue(contact.Target.Id, out var victim)) return ProjectileHitResult.Miss;
                double at = Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond);
                bool hit = ResolveGolemHitLocked(player, g, a, contact.Target.Id, victim, at, count * contact.Multiplier,
                    false, false, out _, fuseBlast: true);
                if (hit) s.Enqueue(() => PublishMinionOutcomes(player));
                return hit ? ProjectileHitResult.Hit : ProjectileHitResult.Miss;
            }) { Quiet = true };
            int limit = Own(Stat.MaxFuseArrowOrbs) is > 0 and var max ? max
                : mods[Stat.MaxFuseArrowOrbs] is > 0 and var modMax ? modMax : 5;
            if (seconds > 0)
                offense = offense with { OnEnd = end => session.AddSpectreExplosiveFuse(end,
                    Math.Max(1, ProjectileRuntime.Time(seconds)), limit, (use, centre, count) =>
                        session.ImpactSpectreExplosiveFuse(use with { Payload = Blast(count) }, centre,
                            Math.Max(1, Math.Floor((15 + perArrow * (count - 1)) * areaScale)))) };
        }
        if (a.Effect is 4375 or 4377 or SpectreSlaveNet)
        {
            var kind = ActionClasses.OfEffect(a.Effect);
            int Own(uint key) => GolemStat(a.Stats, key);
            if (BossKits.SkillGround(kind, BossKits.ActionGround(a.Id, kind), ActionClasses.GroundAt.ProjectileEnd,
                Own, [], null, a.Attack.Spell) is { } ground)
            {
                if (a.Effect == SpectreSlaveNet)
                {
                    int slow = Math.Max(0, -Own(Stat.BaseMovementVelocityPlusPct));
                    double seconds = SkillDurationModifiers.Seconds((int)Math.Round(ground.Seconds * 1000), key => mods[key], Own);
                    offense = offense with { OnEnd = end => session.PlaceDamageGround(end.Position, ground.Radius, seconds,
                        DamageType.Physical, 0, end.At, ground.ArtVariation, tarSlow: slow) };
                }
                else
                    offense = offense with { OnEnd = end => PlaceSpectreFireGround(player, g, a, ground, end) };
            }
        }
        if (spiral)
        {
            int total = Math.Clamp(profile.Count, 2, 256);
            double spanRad = p.SpiralAngle * (Math.PI / 180.0);
            double baseAngle = Math.Atan2(to.Y - from.Y, to.X - from.X);
            double baseSec = SkillsFor(player).CastTimeMs(a.Effect) is > 0 and var ct ? ct / 1000.0 : a.Attack.Seconds;
            double sweepSec = p.SpiralTimeMs > 0
                ? p.SpiralTimeMs / 1000.0 * (baseSec > 0 ? a.Attack.Seconds / baseSec : 1.0)
                : 0.0;
            double reach = Math.Max(profile.Range, maxRange);
            for (int i = 0; i < total; i++)
            {
                double frac = (double)i / (total - 1);
                double offset = p.SpiralStartAngle * (Math.PI / 180.0) + frac * spanRad;
                var dir = new ProjectileVector(Math.Cos(baseAngle + offset), Math.Sin(baseAngle + offset));
                var boltTarget = from + dir * reach;
                var singleProfile = profile with
                {
                    Count = 1,
                    SpreadRadians = 0,
                    HitRule = new(ProjectileHitScope.Projectile),
                };
                double boltAt = now + (sweepSec > 0 ? frac * sweepSec : 0);
                session.Schedule(ProjectileRuntime.Time(boltAt),
                    () => CurrentGameWork && !player.Closed && !player.LeavingArea && !g.Monster.Dead,
                    () => new(singleProfile, owner, owner, 1, from, boltTarget)
                    {
                        Payload = offense, ReturnAnchor = canReturn ? owner : null, ProjectileTargets = landings,
                        TargetSplit = (target, at) => player.Area.Monsters.GetValueOrDefault(target.Id) is { Hostile: true } victim
                            ? ProjectileCurseStat(victim, Stat.ProjectilesHittingSelfSplitIntoX,
                                at / (double)ProjectileRuntime.QuantaPerSecond) : 0
                    });
            }
            return;
        }
        ProjectileUse Shot(ProjectileProfile flight) => new(flight, owner, owner, 1, from, to)
            {
                Payload = offense, ReturnAnchor = canReturn ? owner : null, ProjectileTargets = landings,
                TargetPierce = !a.Attack.Spell && mods[Stat.AlwaysPierceBurningEnemies] != 0
                    ? target => player.Area.Monsters.GetValueOrDefault(target.Id) is { Hostile: true } burning
                        && BurningTarget(player, burning, AreaTime(player))
                    : null,
                ProjectileSpeeds = projectileSpeeds,
                TargetSplit = (target, at) => player.Area.Monsters.GetValueOrDefault(target.Id) is { Hostile: true } victim
                    ? ProjectileCurseStat(victim, Stat.ProjectilesHittingSelfSplitIntoX,
                        at / (double)ProjectileRuntime.QuantaPerSecond) : 0
            };
        if (SpectreFireSpray(a.Effect))
        {
            int count = FireSprayShots(a.Stats);
            double interval = Math.Max(0, g.Monster.BusyUntil - now) / Math.Max(1, count * (1 - a.Contact));
            var shot = profile with { HitRule = new(ProjectileHitScope.Emission) };
            var generation = g.Monster.ActionGeneration;
            for (int i = 0; i < count; i++)
            {
                double releaseAt = now + i * interval;
                session.Schedule(ProjectileRuntime.Time(releaseAt),
                    () => GolemCurrent(player, g) && !g.Monster.Dead && g.Monster.ActionGeneration == generation
                        && MonsterActionFactor(g.Monster, releaseAt) > 0,
                    () => Shot(shot));
            }
            return;
        }
        else if (a.Effect == SpectreHydraBarrage)
        {
            int generation = g.Monster.ActionGeneration;
            int count = Math.Clamp(profile.Count, 1, 256);
            double interval = Math.Max(0, g.Monster.BusyUntil - now) / count;
            var arrow = profile with { Count = 1, SpreadRadians = 0, HitRule = new(ProjectileHitScope.Projectile) };
            System.Diagnostics.Debug.Assert(interval == 0 || now + (count - 1) * interval <= g.Monster.BusyUntil);
            for (int i = 0; i < count; i++)
                session.Schedule(ProjectileRuntime.Time(now + i * interval),
                    () => GolemCurrent(player, g) && !g.Monster.Dead && g.Monster.ActionGeneration == generation,
                    () => Shot(arrow));
            return;
        }
        session.Schedule(ProjectileRuntime.Time(now), () => CurrentGameWork && !player.Closed && !player.LeavingArea,
            () => Shot(profile));
    }

    const int SpectreTornadoShot = 3998, SpectreDockhandIceShot = 2268;
    static bool SpectreFireSpray(int effect) => effect is 2358 or 2359;
    static int FireSprayShots(IReadOnlyDictionary<uint, int> stats) =>
        1 + Math.Clamp(GolemStat(stats, Stat.SkillRepeatCount), 0, 63);

    static void GolemMeteorLocked(Player player, GolemState.Golem g, double now)
    {
        if (g.Abilities.FirstOrDefault(a => a.Effect == 5268) is not { } a) return;
        GolemReserveLocked(player, g, a, 0, null, g.Monster.Walk.Position(now), now);
    }

    public static void GolemHazardsLocked(Player player, GolemState.Golem g, double now)
    {
        if (InGracePeriod(player)) return;
        bool? coldOnly = null;
        foreach (var hazard in g.Hazards.ToArray())
        {
            bool suppressed = hazard.Effect != 5908 && hazard.Type != DamageType.Cold
                && (coldOnly ??= CharacterPlayerStats(player).GetValueOrDefault(Stat.MinionDealNoNonColdDamage) != 0);
            if (suppressed) hazard.DamageCarry.Clear();
            double from = hazard.LastAt;
            double through = Math.Min(now, hazard.Until);
            double elapsed = Math.Max(0, through - from); hazard.LastAt = through;
            double activeSeconds = 0;
            int recentDamageIncrease = 0;
            if (hazard.UnitDamagePerSecond != 0 && g.Definition.IsGolem && double.IsFinite(g.SummonedAt))
            {
                activeSeconds = Math.Max(0, Math.Min(through, g.SummonedAt + 8) - Math.Max(from, g.SummonedAt));
                // Read the current source even when this delayed interval has already crossed the boundary.
                recentDamageIncrease = GolemStat(g.Player, Stat.GolemDamagePlusPctIfSummonedInPast8Seconds);
            }
            double normalMultiplier = Math.Max(0, 1 + hazard.NormalDamageIncrease / 100.0);
            double conditionalMultiplier = Math.Max(0,
                1 + (hazard.NormalDamageIncrease + recentDamageIncrease) / 100.0);
            double deltaDamagePerSecond = hazard.UnitDamagePerSecond * (conditionalMultiplier - normalMultiplier);
            var centre = hazard.Follows ? g.Monster.Walk.Position(now) : hazard.At;
            foreach (var (id, m) in SnapshotMonstersNear(player.Area, centre, hazard.Radius, now,
                includeNonTargetable: true))
            {
                if (!m.Hostile || m.Dead || m.Invulnerable || m.NonTargetable || Dist(m.Walk.Position(now), centre) > hazard.Radius) continue;
                if (hazard.Effect == 5908)
                {
                    if (now < hazard.Until && now >= hazard.NextDischarge
                        && g.Abilities.FirstOrDefault(a => a.Effect == 5908) is { } orb)
                    {
                        GolemHitLocked(player, g, LightningOrbEchoes.TryGetValue(hazard, out var echo) ? echo : orb, id, m, now);
                        hazard.NextDischarge = now + 1;
                    }
                    continue;
                }
                if (hazard.Wither)
                {
                    if (elapsed > 0 && m.Withered.Count > 0)
                    {
                        int expirePct = g.Abilities.FirstOrDefault(a => a.Effect == hazard.Effect) is { } maelstrom
                            ? GolemStat(maelstrom.Stats, Stat.WitherExpireSpeedPlusPct) : -100;
                        double pauseSeconds = elapsed * Math.Clamp(-expirePct / 100.0, 0, 1);
                        if (pauseSeconds > 0)
                        {
                            var witherResistances = CurrentWitherResistances(m);
                            for (int wi = 0; wi < m.Withered.Count; wi++)
                            {
                                var stack = m.Withered[wi];
                                if (stack.Until > from) ExtendTimedWitherStack(m, wi, pauseSeconds, witherResistances);
                            }
                        }
                    }
                    if (now >= hazard.Carry.GetValueOrDefault(id, double.NegativeInfinity))
                    {
                        ApplyWitherStacksLocked(m, 1, 4,
                            key => key == Stat.WitheredEffectPlusPct
                                ? GolemStat(g.Own, Stat.MinionWitheredEffectPlusPct) + g.Monster.Mods.Effects[Stat.WitheredEffectPlusPct]
                                : 0, now);
                        hazard.Carry[id] = now + .3;
                    }
                }
                if (suppressed || m.Effects.IsImmuneTo(hazard.Type)) continue;
                double taken = Taken();
                double normalDamage = hazard.DamagePerSecond * elapsed, recentDamage = deltaDamagePerSecond * activeSeconds;
                if (MaimDotTaken.TryGetValue(m, out var maim) && maim.Overlaps(from, through))
                {
                    normalDamage *= maim.Average(from, through, percent => Taken(percent));
                    if (recentDamage != 0)
                        recentDamage *= maim.Average(Math.Max(from, g.SummonedAt), Math.Min(through, g.SummonedAt + 8),
                            percent => Taken(percent));
                    taken = 1;
                }
                double raw = (normalDamage + recentDamage) * MeatShieldDamage(player, g.Own, m, now);
                // Taken already accounts for the target's resistance, including inside each maim interval.
                double total = raw * taken + hazard.DamageCarry.GetValueOrDefault(id);
                int damage = (int)Math.Clamp(Math.Floor(total + 1e-9), 0, int.MaxValue);
                hazard.DamageCarry[id] = Math.Max(0, total - damage);
                if (damage <= 0 || ApplyMonsterIndirectDamageLocked(player, m, damage, hazard.Type == DamageType.Chaos ? damage : 0, allyAt: centre,
                    damageOverTimeType: hazard.Type) is not { } hit) continue;
                if (hit.StageStarts) { CommitBossStage(player, id, m, now); hit = hit with { StageStarts = false }; }
                CommitMinionHitLocked(player, id, m, hit, damage, now, $"golem {g.Id:x} ground damage",
                    source: g.Monster, skill: g.Own, fighter: g, damageOverTime: true);

                double Taken(int? maimTaken = null) => MonsterDotTaken(m, hazard.Type, now, maimTaken, spell: true);
            }
            if (now >= hazard.Until)
            {
                if (hazard.Object is uint obj) player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(obj), null, WorldId: obj, RemovesObject: true));
                g.Hazards.Remove(hazard);
            }
        }
    }
}
