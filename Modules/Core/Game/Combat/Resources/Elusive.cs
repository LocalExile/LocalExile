using System.Runtime.CompilerServices;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public sealed class ElusiveState
{
    public object? Rules;
    public int Epoch;
    public int? LowLifeThreshold;
    public string Source = "";
    public int? NightbladeMultiplier;
    public bool FromWitheringStep, FromVaalUse;
    public double Started, CarriedAge, Initial, Rate = 20, Minimum, RisingSeconds;
    public ushort Buff;
    public ElusiveGrant Grant;
    public bool LastDisplayedActive;
    public int LastDisplayedPercent = int.MinValue;
    public GameArea? LastDisplayedArea;
    public readonly HashSet<ushort> Retired = [];
    public double Age(double now) => CarriedAge + Math.Max(0, now - Started);
    public double Effect(double now)
    {
        if ((Source.Length == 0 && NightbladeMultiplier is null && !FromWitheringStep && !FromVaalUse) || Initial <= 0) return 0;
        double age = Age(now), rise = Math.Min(age, RisingSeconds);
        double effect = Initial + Rate * rise - Rate * Math.Max(0, age - RisingSeconds);
        return effect > Minimum || (RisingSeconds > 0 && age < RisingSeconds && Initial + Rate * RisingSeconds > Minimum && effect > 0)
            ? effect : 0;
    }
    public double Remaining(double now) => Math.Max(0, RisingSeconds * 2 + (Initial - Minimum) / Rate - Age(now));
    public void Clear()
    {
        if (Buff != 0) Retired.Add(Buff);
        Buff = 0; Source = ""; NightbladeMultiplier = null; FromWitheringStep = FromVaalUse = false;
        Started = CarriedAge = Initial = Minimum = RisingSeconds = 0; Rate = 20;
    }
}

public readonly record struct ElusiveGrant(int Critical, int Kill, int Effect, int PowerEffect, int LosePower, int LossRate, int Minimum, int RisingMs)
{
    public int RemovalChanceThresholdPct { get; init; }
}

public static partial class Game
{
    public const uint ElusiveOnCritical = Stat.GainElusiveOnCritPctChance, ElusiveOnKill = Stat.GainElusiveOnKillChancePct;
    const uint ElusiveOnLowLife = Stat.GainElusiveOnReachingLowLife;
    public const ushort ElusiveBuffRow = 1374;
    static readonly Store<Player, ElusiveState> Elusives = new();
    public static ElusiveState ElusiveOf(Player player) => Elusives.GetOrCreateValue(player);
    public sealed record CarriedElusive(string Source, double Age, double Initial, double Rate, double Minimum, double RisingSeconds)
    {
        public int? NightbladeMultiplier { get; init; }
        public bool FromWitheringStep { get; init; }
        public bool FromVaalUse { get; init; }
    }

    static IReadOnlyDictionary<string, bool> RequalifyElusive(Player player, IReadOnlyDictionary<string, bool> flags,
        IReadOnlyDictionary<uint, int> raw, IEnumerable<Item>? activeItems = null) =>
        RequalifyElusive(player, flags, raw, activeItems, out _);

    /// <param name="qualified">What this call derived, null while leaving the area. Taken from its own inputs: the live
    /// state may already hold a grant another path wrote.</param>
    static IReadOnlyDictionary<string, bool> RequalifyElusive(Player player, IReadOnlyDictionary<string, bool> flags,
        IReadOnlyDictionary<uint, int> raw, IEnumerable<Item>? activeItems, out ElusiveQualification? qualified)
    {
        qualified = null;
        if (player.LeavingArea) return WithFlags(flags, ("_while_affected_by_elusive", false), ("_while_elusive", false), ("_while_you_have_elusive", false));
        var state = ElusiveOf(player);
        bool alive = CurrentGameWork && !player.Closed && !player.RageRetired && player.PlayerLife > 0;
        int Get(uint n) => GolemStat(raw, n);
        bool lowLifeSource = alive && Get(ElusiveOnLowLife) > 0;
        int? lowLifeThreshold = lowLifeSource ? LowLifeThresholdPct(raw) : null;
        state.LowLifeThreshold = lowLifeThreshold;
        string identity = "";
        if (alive && (Get(ElusiveOnCritical) > 0 || Get(ElusiveOnKill) > 0 || lowLifeSource))
        {
            var sources = ItemsOf(player).EquipmentSnapshot()
                .Where(e => activeItems is null ? !IsInactive(player, e.Item.Id) : activeItems.Any(i => ReferenceEquals(i, e.Item.Item)))
                .Where(e => PlainItemSum(e.Item.Item, ItemsFor(player).Mods) is var item
                    && (item.GetValueOrDefault(ElusiveOnCritical) > 0 || item.GetValueOrDefault(ElusiveOnKill) > 0
                        || item.GetValueOrDefault(ElusiveOnLowLife) > 0))
                .Select(e => e.Item.Id).Order();
            identity = string.Join(',', sources) + ":" + Get(ElusiveOnCritical) + ":" + Get(ElusiveOnKill) + ":" + Get(ElusiveOnLowLife)
                + ":" + string.Join(',', player.Character.Passives.Where(n => PassivesFor(player).Find(n)?.Stats.Any(s =>
                    s.Key is ElusiveOnCritical or ElusiveOnKill or ElusiveOnLowLife) == true).Order());
            ResourceEffectsOf(player);
        }
        if (!ReferenceEquals(state.Rules, CombatLifetime) || state.Epoch != player.ProjectileEpoch || !alive
            || (state.NightbladeMultiplier is null && !state.FromWitheringStep && !state.FromVaalUse && state.Source != identity))
        {
            state.Clear(); state.Rules = CombatLifetime; state.Epoch = player.ProjectileEpoch;
        }
        state.Source = identity;
        var grant = ElusiveGrantFrom(raw);
        state.Grant = grant;
        qualified = new(identity, grant, lowLifeThreshold);
        double now = ResourceEffectsTime(player);
        bool running = alive && state.Effect(now) > 0;
        player.ElusiveUntil = running ? now + state.Remaining(now) : 0;
        return WithFlags(flags, ("_while_affected_by_elusive", running), ("_while_elusive", running), ("_while_you_have_elusive", running));
    }

    /// <summary>What RequalifyElusive derives from the worn items, passives and stats, without the running effect.
    /// A class: it is published on the shared stat source cache, where a reader sees it whole or not at all.</summary>
    internal sealed record ElusiveQualification(string Source, ElusiveGrant Grant, int? LowLifeThreshold);

    static bool ElusiveStillQualified(Player player, ElusiveQualification qualified) =>
        Elusives.TryGetValue(player, out var state) && state.Source == qualified.Source && state.Grant == qualified.Grant
        && state.LowLifeThreshold == qualified.LowLifeThreshold;

    static ElusiveGrant ElusiveGrantFrom(IReadOnlyDictionary<uint, int> raw)
    {
        int Input(uint key) => GolemStat(raw, key);
        return new(Input(ElusiveOnCritical), Input(ElusiveOnKill),
            Input(Stat.ElusiveEffectPlusPct) + Input(Stat.ElusiveEffectOnSelfPlusPct) + Input(Stat.BuffEffectOnSelfPlusPct),
            Input(Stat.ElusiveEffectOnSelfPlusPctPerPowerCharge), Input(Stat.LoseAPowerChargeWhenYouGainElusivePctChance),
            Input(Stat.ElusiveLossRatePlusPct), Input(Stat.ElusiveMinimumEffectPct), Input(Stat.ElusiveTicksUpInsteadForXMs))
        {
            RemovalChanceThresholdPct = Input(Stat.ElusiveHas50PctChanceToBeRemovedAndReappliedAtPctElusiveEffect),
        };
    }

    static double ResolveElusiveMinimum(int baseMinimum, int removalThresholdPct, double peakEffect, Random rng)
    {
        double minimum = Math.Max(0, baseMinimum);
        if (removalThresholdPct > minimum && peakEffect > removalThresholdPct
            && GameServer.Core.World.RandomRolls.Chance(50, 100, rng))
            minimum = removalThresholdPct;
        return minimum;
    }

    public static bool TryGainElusiveLocked(Player player, bool critical, bool kill, double now, Random? random = null) =>
        TryGainElusiveLocked(player, critical, kill, now, random, null);

    static bool TryGainElusiveLocked(Player player, bool critical, bool kill, double now, Random? random,
        IReadOnlyDictionary<uint, int>? skillStats, bool reachingLowLife = false)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return false;
        var state = ElusiveOf(player);
        if (!ReferenceEquals(state.Rules, CombatLifetime) || state.Epoch != player.ProjectileEpoch) return false;
        if (state.Effect(now) > 0) return false; // An existing Elusive cannot be refreshed.
        var input = state.Grant;
        var rng = random ?? AreaRng(player);
        int Skill(uint key) => skillStats?.GetValueOrDefault(key) ?? 0;
        bool nightblade = critical && Skill(Stat.SupportedByNightblade) != 0
            && GameServer.Core.World.RandomRolls.Chance(Skill(ElusiveOnCritical), 100, rng);
        bool fromCharacter = !nightblade && state.Source.Length != 0
            && ((critical && GameServer.Core.World.RandomRolls.Chance(input.Critical, 100, rng))
                || (kill && GameServer.Core.World.RandomRolls.Chance(input.Kill, 100, rng))
                || reachingLowLife && state.LowLifeThreshold is not null);
        if (!nightblade && !fromCharacter) return false;
        return StartElusiveLocked(player, state, now, rng, nightblade ? skillStats : null, fromVaalUse: false);
    }

    static void GrantLowLifeElusiveLocked(Player player)
    {
        if (player.PlayerLife == 0 || player.PlayerLife >= player.PreviousLife
            || !Elusives.TryGetValue(player, out var state) || state.LowLifeThreshold is not int threshold
            || !LowLife.Is(player.PlayerLife, player.PlayerMaxLife, threshold)
            || LowLife.Is(player.PreviousLife, player.PlayerMaxLife, threshold)) return;
        TryGainElusiveLocked(player, critical: false, kill: false, ResourceEffectsTime(player),
            random: null, skillStats: null, reachingLowLife: true);
    }

    static void GrantVaalElusiveLocked(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return;
        var raw = CharacterStatSources(player).Stats;
        var state = ElusiveOf(player);
        if (!ReferenceEquals(state.Rules, CombatLifetime) || state.Epoch != player.ProjectileEpoch)
        {
            state.Clear();
            state.Rules = CombatLifetime;
            state.Epoch = player.ProjectileEpoch;
        }
        state.Grant = ElusiveGrantFrom(raw);
        double now = ResourceEffectsTime(player);
        if (state.Effect(now) > 0) return;
        if (StartElusiveLocked(player, state, now, AreaRng(player), null, fromVaalUse: true))
            ElusivePresentation(player);
    }

    static bool TryGainElusiveOnBlockLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now, Random rng)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return false;
        var state = ElusiveOf(player);
        if (!ReferenceEquals(state.Rules, CombatLifetime) || state.Epoch != player.ProjectileEpoch)
        {
            state.Clear();
            state.Rules = CombatLifetime;
            state.Epoch = player.ProjectileEpoch;
        }
        if (state.Effect(now) > 0) return false; // An existing Elusive cannot be refreshed.
        state.Grant = ElusiveGrantFrom(stats);
        return StartElusiveLocked(player, state, now, rng, null, fromVaalUse: false);
    }

    static bool StartElusiveLocked(Player player, ElusiveState state, double now, Random rng,
        IReadOnlyDictionary<uint, int>? nightblade, bool fromVaalUse)
    {
        var input = state.Grant;
        if (nightblade is not null || fromVaalUse) ResourceEffectsOf(player);
        var charges = ChargesOf(player);
        if (!charges.Converted(ChargeType.Power) && GameServer.Core.World.RandomRolls.Chance(
            input.LosePower, 100, rng)) charges.Spend(ChargeType.Power);
        int power = StandardChargeCount(player, ChargeType.Power);
        state.Started = now; state.CarriedAge = 0;
        state.NightbladeMultiplier = nightblade?.GetValueOrDefault(Stat.NightbladeElusiveGrantsCriticalStrikeMultiplierPlusToSupportedSkills);
        state.FromWitheringStep = false;
        state.FromVaalUse = fromVaalUse;
        state.Initial = Math.Max(0, 100d + input.Effect + (double)power * input.PowerEffect
            + (nightblade is null ? 0 : nightblade.GetValueOrDefault(Stat.ElusiveEffectPlusPct)
                + (double)nightblade.GetValueOrDefault(Stat.SkillsSupportedByNightbladeHaveElusiveEffectPlusPct)
                + StatSourceValues(player).GetValueOrDefault(Stat.SkillsSupportedByNightbladeHaveElusiveEffectPlusPct)));
        state.Rate = 20 * Math.Max(.01, 1 + input.LossRate / 100d);
        state.RisingSeconds = Math.Max(0, input.RisingMs) / 1000d;
        state.Minimum = ResolveElusiveMinimum(input.Minimum, input.RemovalChanceThresholdPct,
            state.Initial + state.Rate * state.RisingSeconds, rng);
        state.LastDisplayedPercent = int.MinValue;
        player.ElusiveUntil = now + state.Remaining(now);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.ElusiveActive) | (1UL << (int)SkillDynamicKey.NightbladeElusive));
        return state.Effect(now) > 0;
    }

    // The floored critical multiplier Nightblade grants at the current Elusive effect. Used as the dynamic snapshot
    // value so the cached skill records change only when the whole-point result does, not continuously as Elusive decays.
    internal static int NightbladeElusiveMultiplier(Player player)
    {
        if (!Elusives.TryGetValue(player, out var state) || state.NightbladeMultiplier is not int modifier) return 0;
        return (int)Math.Floor(modifier * ElusiveFactor(player) + 1e-9);
    }

    static int NightbladeCriticalMultiplier(Player player, IReadOnlyDictionary<uint, int> skill)
    {
        if (skill.GetValueOrDefault(Stat.SupportedByNightblade) == 0) return 0;
        int result = NightbladeElusiveMultiplier(player);
        if (SkillDynamic.Tracker is not null) SkillDynamic.RecordInt(SkillDynamicKey.NightbladeElusive, result);
        return result;
    }

    // The next time the Elusive effect changes a cached whole-number result or ends (for ActiveSkillSet validity).
    internal static double? ElusiveNextChangeAt(Player player, double now)
    {
        if (!Elusives.TryGetValue(player, out var state)) return null;
        double effect = state.Effect(now);
        if (effect <= 0) return null;
        double next = now + Math.Max(0, state.Remaining(now)) + 1e-6;
        if (state.NightbladeMultiplier is int modifier and > 0)
        {
            double age = state.Age(now), rate = state.Rate;
            bool rising = age < state.RisingSeconds;
            if (rate > 0)
            {
                int current = (int)Math.Floor(modifier * effect / 100.0 + 1e-9);
                int target = rising ? current + 1 : current;
                double threshold = (target - 1e-9) * 100.0 / modifier;
                double delta = (threshold - effect) / (rising ? rate : -rate);
                if (delta > 0 && double.IsFinite(delta)) next = Math.Min(next, now + delta + 1e-6);
            }
            if (rising && state.RisingSeconds > age) next = Math.Min(next, now + state.RisingSeconds - age + 1e-6);
        }
        return double.IsFinite(next) ? next : null;
    }

    static (int Movement, int Avoid) ElusivePanelState(Player player)
    {
        if (!Elusives.TryGetValue(player, out var state)) return default;
        double now = ResourceEffectsTime(player), effect = state.Effect(now);
        if (effect > 0 && state.Rate > 0)
        {
            // The effect rises, then falls, linearly: the next whole point of movement speed (30% at full effect), or
            // the end, whichever is first.
            int movement = (int)Math.Floor(30 * effect / 100 + 1e-9);
            double age = state.Age(now), seconds = age < state.RisingSeconds
                ? Math.Min(state.RisingSeconds - age, ((movement + 1) * 100 / 30.0 - effect) / state.Rate)
                : Math.Min((effect - movement * 100 / 30.0) / state.Rate, (effect - state.Minimum) / state.Rate);
            StatsChangeAt(now + Math.Max(seconds, 0) + 1e-6, () => ResourceEffectsTime(player));
        }
        return ((int)Math.Clamp(Math.Floor(30 * effect / 100 + 1e-9), 0, int.MaxValue),
            (int)Math.Clamp(Math.Floor(15 * effect / 100 + 1e-9), 0, int.MaxValue));
    }
    static Dictionary<uint, int> WithElusive(Player player, Dictionary<uint, int> sources)
    {
        var (movement, avoid) = ElusivePanelState(player);
        void Add(uint n, int value)
        { if (n is var key) sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + value); }
        if (player.StatSourcesCache?.Key.Flags?.GetValueOrDefault("_while_affected_by_elusive") == true)
        {
            Add(Stat.AffectedByElusive, 1); Add(Stat.BaseMovementVelocityPlusPct, movement);
        }
        return sources;
    }
    internal static bool GrantWitheringStepElusiveLocked(Player player, IReadOnlyDictionary<uint, int> skillStats,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return false;
        double now = ResourceEffectsTime(player);
        var state = ElusiveOf(player);
        state.Rules = CombatLifetime;
        state.Epoch = player.ProjectileEpoch;
        int Input(uint key) => GolemStat(playerStats, key);
        int effectBonus = Input(Stat.ElusiveEffectPlusPct) + Input(Stat.ElusiveEffectOnSelfPlusPct)
            + Input(Stat.BuffEffectOnSelfPlusPct)
            + GolemStat(skillStats, Stat.ElusiveEffectPlusPct)
            + Input(Stat.SlitherElusiveEffectPlusPct) + GolemStat(skillStats, Stat.SlitherElusiveEffectPlusPct);
        int powerEffect = Input(Stat.ElusiveEffectOnSelfPlusPctPerPowerCharge);
        int losePower = Input(Stat.LoseAPowerChargeWhenYouGainElusivePctChance);
        int lossRate = Input(Stat.ElusiveLossRatePlusPct);
        int minimum = Input(Stat.ElusiveMinimumEffectPct);
        int risingMs = Input(Stat.ElusiveTicksUpInsteadForXMs);
        int removalThreshold = Input(Stat.ElusiveHas50PctChanceToBeRemovedAndReappliedAtPctElusiveEffect);
        ResourceEffectsOf(player);
        var charges = ChargesOf(player);
        if (!charges.Converted(ChargeType.Power) && GameServer.Core.World.RandomRolls.Chance(losePower, 100, AreaRng(player)))
            charges.Spend(ChargeType.Power);
        int power = StandardChargeCount(player, ChargeType.Power);
        state.Started = now;
        state.CarriedAge = 0;
        state.NightbladeMultiplier = null;
        state.FromWitheringStep = true;
        state.FromVaalUse = false;
        state.Initial = Math.Max(0, 100d + effectBonus + (double)power * powerEffect);
        state.Rate = 20 * Math.Max(.01, 1 + lossRate / 100d);
        state.RisingSeconds = Math.Max(0, risingMs) / 1000d;
        state.Minimum = ResolveElusiveMinimum(minimum, removalThreshold,
            state.Initial + state.Rate * state.RisingSeconds, AreaRng(player));
        state.LastDisplayedPercent = int.MinValue;
        player.ElusiveUntil = now + state.Remaining(now);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.ElusiveActive) | (1UL << (int)SkillDynamicKey.NightbladeElusive));
        ElusivePresentation(player);
        return state.Effect(now) > 0;
    }

    internal static void ClearElusiveLocked(Player player)
    {
        player.ElusiveUntil = 0;
        if (Elusives.TryGetValue(player, out var state))
        {
            state.Clear();
            state.LastDisplayedActive = false;
            state.LastDisplayedPercent = int.MinValue;
            state.LastDisplayedArea = null;
        }
        player.Area.Buffs.Clear(player.Id, ElusiveBuffRow, player.Id);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.ElusiveActive) | (1UL << (int)SkillDynamicKey.NightbladeElusive));
    }

    public static CarriedElusive? CaptureElusive(Player player, double at) =>
        Elusives.TryGetValue(player, out var state) && state.Effect(at) > 0
            ? new(state.Source, state.Age(at), state.Initial, state.Rate, state.Minimum, state.RisingSeconds)
            { NightbladeMultiplier = state.NightbladeMultiplier, FromWitheringStep = state.FromWitheringStep,
                FromVaalUse = state.FromVaalUse } : null;
    public static void RestoreElusive(Player player, CarriedElusive value, double at)
    {
        var state = ElusiveOf(player); state.Clear(); state.Rules = CombatLifetime; state.Epoch = player.ProjectileEpoch;
        state.LastDisplayedActive = false; state.LastDisplayedPercent = int.MinValue; state.LastDisplayedArea = null;
        state.Source = value.Source; state.Started = at; state.CarriedAge = value.Age;
        state.NightbladeMultiplier = value.NightbladeMultiplier;
        state.FromWitheringStep = value.FromWitheringStep;
        state.FromVaalUse = value.FromVaalUse;
        state.Initial = value.Initial; state.Rate = value.Rate; state.Minimum = value.Minimum; state.RisingSeconds = value.RisingSeconds;
        SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.ElusiveActive) | (1UL << (int)SkillDynamicKey.NightbladeElusive));
    }
    public static void RetireElusive(Player player)
    {
        player.ElusiveUntil = 0;
        if (!Elusives.TryGetValue(player, out var state)) return;
        state.Clear();
        state.LastDisplayedActive = false; state.LastDisplayedPercent = int.MinValue; state.LastDisplayedArea = null;
        foreach (ushort b in state.Retired) player.RetiredResourceBuffs.Add((player.Id, b)); state.Retired.Clear();
        SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.ElusiveActive) | (1UL << (int)SkillDynamicKey.NightbladeElusive));
    }
    public static Task SendElusive(Player player) =>
        SendWorldRecords(player, player.Id, () => ElusivePresentation(player));
    public static byte[][]? ElusivePresentation(Player player)
    {
        var state = ElusiveOf(player);
        state.Retired.Clear();
        double now = ResourceEffectsTime(player);
        if (ElusiveFactor(player) <= 0)
        {
            if (state.LastDisplayedActive || state.LastDisplayedArea is null || !ReferenceEquals(state.LastDisplayedArea, player.Area))
            {
                state.LastDisplayedActive = false;
                state.LastDisplayedPercent = int.MinValue;
                state.LastDisplayedArea = player.Area;
                player.Area.Buffs.Clear(player.Id, ElusiveBuffRow, player.Id);
            }
        }
        else
        {
            int pct = ElusiveDisplayPercent(player);
            if (!state.LastDisplayedActive || state.LastDisplayedPercent != pct || !ReferenceEquals(state.LastDisplayedArea, player.Area))
            {
                state.LastDisplayedActive = true;
                state.LastDisplayedPercent = pct;
                state.LastDisplayedArea = player.Area;
                player.Area.Buffs.Keep(player.Id, new(ElusiveBuffRow, player.Id, U68: Buff.Seconds(state.Remaining(now)),
                    U82: unchecked((ushort)(pct - 100))));
            }
        }
        return null;
    }
}
