using System.Runtime.CompilerServices;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

// An effect may settle before the recovery owner reads the player's stats. Store
// exposure under each destination's guard window, then shift once when paying it.
internal sealed class SelfFireExposure
{
    internal readonly double[] Guarded = new double[5], Carry = new double[5];
    internal double Bypass;
    internal bool Pending => Guarded.Any(amount => amount > 0);

    internal void Accrue(Player player, double from, double until, double rate)
    {
        if (until <= from || rate <= 0) return;
        foreach (var type in DamageTypes.ConversionOrder)
            Guarded[(int)type] += Game.GuardDamageOverTime(player, type).Seconds(from, until) * rate;
    }

    internal void Clear()
    {
        Array.Clear(Guarded);
        Array.Clear(Carry);
        Bypass = 0;
    }
}

public sealed class HerEmbraceState
{
    public object? Rules;
    public int Epoch;
    public int GainMilliseconds, Degeneration;
    public uint[] Hosts = [];
    public double Until, At, PerSecond, ShownUntil;
    public double Pending
    {
        get => Exposure.Guarded[(int)DamageType.Fire];
        set => Array.Fill(Exposure.Guarded, value);
    }
    public double TakenCarry
    {
        get => Exposure.Carry[(int)DamageType.Fire];
        set => Exposure.Carry[(int)DamageType.Fire] = value;
    }
    public double BypassCarry
    {
        get => Exposure.Bypass;
        set => Exposure.Bypass = value;
    }
    internal readonly SelfFireExposure Exposure = new();
    public double ExpiryRate = 1;
    public ushort Buff;
    public readonly HashSet<ushort> Retired = [];
    public void Settle(double now)
    {
        double end = Math.Min(now, Until);
        if (end > At)
            for (int i = 0; i < Exposure.Guarded.Length; i++) Exposure.Guarded[i] += (end - At) * PerSecond;
        At = Math.Max(At, now);
    }
    public void Clear()
    {
        Exposure.Clear();
        if (Buff != 0) Retired.Add(Buff);
        Buff = 0; Hosts = []; Until = At = PerSecond = ShownUntil = 0;
        ExpiryRate = 1;
    }
}

public static partial class Game
{
    public const uint HerEmbraceGain = Stat.GainHerEmbraceForXMsOnEnemyIgnited;
    public const uint HerEmbraceDegen = Stat.PctMaximumEsAndLifeTakenAsFireDamagePerMinutePerLevelWhileInHerEmbrace;
    public const ushort HerEmbraceBuffRow = 979;
    static readonly Store<Player, HerEmbraceState> HerEmbraces = new();
    public static HerEmbraceState HerEmbraceOf(Player player) => HerEmbraces.GetOrCreateValue(player);
    public sealed record CarriedHerEmbrace(uint[] Hosts, double Seconds, double Pending, double TakenCarry, double BypassCarry)
    {
        internal double[]? Guarded { get; init; }
        internal double[]? TypedCarry { get; init; }
    }

    static void SettleHerEmbrace(Player player, HerEmbraceState state, double now)
    {
        state.Exposure.Accrue(player, state.At, Math.Min(state.Until, now), state.PerSecond);
        state.At = Math.Max(state.At, now);
    }

    static IReadOnlyDictionary<string, bool> RequalifyHerEmbrace(Player player, IReadOnlyDictionary<string, bool> flags,
        IEnumerable<Item>? activeItems = null, IReadOnlyDictionary<uint, int>? raw = null)
    {
        if (player.LeavingArea) return WithFlags(flags, ("_while_in_her_embrace", false));
        var state = HerEmbraceOf(player);
        var active = activeItems?.ToArray();
        bool alive = CurrentGameWork && !player.Closed && !player.RageRetired && player.PlayerLife > 0;
        var hosts = alive ? ItemsOf(player).EquipmentSnapshot()
            .Where(e => active is null ? !IsInactive(player, e.Item.Id) : active.Any(i => ReferenceEquals(i, e.Item.Item)))
            .Where(e => PlainItemSum(e.Item.Item, ItemsFor(player).Mods).GetValueOrDefault(HerEmbraceGain) > 0)
            .Select(e => e.Item.Id).Order().ToArray() : [];
        double now = ResourceEffectsTime(player);
        if (hosts.Length > 0) ResourceEffectsOf(player);
        if (!ReferenceEquals(state.Rules, CombatLifetime) || state.Epoch != player.ProjectileEpoch || !state.Hosts.SequenceEqual(hosts))
        {
            state.Clear(); state.Rules = CombatLifetime; state.Epoch = player.ProjectileEpoch; state.Hosts = hosts; state.At = now;
            SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBurning);
        }
        raw ??= player.StatSourcesCache?.Sources;
        state.GainMilliseconds = raw is null ? 0 : GolemStat(raw, HerEmbraceGain);
        state.Degeneration = raw is null ? 0 : GolemStat(raw, HerEmbraceDegen);
        SettleHerEmbrace(player, state, now);
        bool embraced = alive && state.Hosts.Length > 0 && now < state.Until;
        if (embraced) StatsChangeAt(state.Until, () => ResourceEffectsTime(player));
        return WithFlags(flags, ("_while_in_her_embrace", embraced));
    }

    public static void HerEmbraceOnIgniteLocked(Player player, double now)
    {
        if (player.LeavingArea || player.Paused || player.PlayerLife == 0 || !CurrentGameWork) return;
        var state = HerEmbraceOf(player);
        int duration = state.GainMilliseconds;
        if (duration <= 0 || state.Hosts.Length == 0) return;
        SettleHerEmbrace(player, state, now);
        double rate = RecipientEffectTime.Rate(1, PlayerStatValues(player).GetValueOrDefault);
        state.Until = Math.Max(RecipientEffectTime.RetimedDeadline(state.Until, now, state.ExpiryRate, rate),
            now + duration / (1000d * rate));
        state.ExpiryRate = rate;
        player.Area.Buffs.Set(player.Id, HerEmbraceBuff(player, state, now));
        state.PerSecond = Math.Max(0, state.Degeneration) * (double)player.Pools.Level
            * ((double)player.PlayerMaxLife + player.Pools.EnergyShield) / 6000d;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBurning);
    }

    static Dictionary<uint, int> WithHerEmbrace(Player player, Dictionary<uint, int> sources)
    {
        var state = HerEmbraceOf(player);
        if (player.StatSourcesCache?.Key.Flags?.GetValueOrDefault("_while_in_her_embrace") != true) return sources;
        void Add(uint name, int value)
        {
            if (name is var key) sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + value);
        }
        Add(Stat.HasHerEmbrace, 1); Add(Stat.BaseCannotBeStunned, 1);
        Add(Stat.SwordPhysicalDamagePctToAddAsFire, 123);
        if (WeaponProfileFor(player, activeSet: true).Sword) Add(Stat.AttackPhysicalDamagePctToAddAsFire, 123);
        Add(Stat.BurningGroundEffectOnSelfPlusPct, -100);
        foreach (string ailment in new[] { "freeze", "chill", "ignite" }) Add(Stat.Of($"base_immune_to_{ailment}"), 1);
        Add(Stat.AttackSpeedPlusPct, 20); Add(Stat.BaseCastSpeedPlusPct, 20); Add(Stat.BaseMovementVelocityPlusPct, 20);
        int coefficient = GolemStat(sources, HerEmbraceDegen);
        state.Degeneration = coefficient;
        state.PerSecond = Math.Max(0, coefficient) * (double)player.Pools.Level
            * ((double)player.PlayerMaxLife + player.Pools.EnergyShield) / 6000d;
        return sources;
    }

    public static int AdvanceHerEmbraceDamageLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (!HerEmbraces.TryGetValue(player, out var state) || state.Hosts.Length == 0
            || state.Until <= 0 && !state.Exposure.Pending) return 0;
        RequalifyHerEmbrace(player, new Dictionary<string, bool>());
        double rate = RecipientEffectTime.Rate(1, stats.GetValueOrDefault);
        if (rate != state.ExpiryRate && state.Until > now)
        {
            state.Until = RecipientEffectTime.RetimedDeadline(state.Until, now, state.ExpiryRate, rate);
            state.ExpiryRate = rate;
            System.Diagnostics.Debug.Assert(state.Until >= now);
            if (state.Until > now)
                player.Area.Buffs.Set(player.Id, HerEmbraceBuff(player, state, now));
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        SettleHerEmbrace(player, state, now);
        return TakeSelfFireDamage(player, now, stats, state.Exposure);
    }

    static int TakeSelfFireDamage(Player player, double now, IReadOnlyDictionary<uint, int> stats,
        SelfFireExposure exposure)
    {
        if (!exposure.Pending) return 0;
        int Get(uint name) => GolemStat(stats, name);
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || InGracePeriod(player) || InTown(player)
            || player.Immune || HardcoreProgressBlocked(player) || Get(Stat.BaseCannotBeDamaged) != 0)
        {
            Array.Clear(exposure.Guarded);
            return 0;
        }
        var immune = PlayerImmunities(player, stats);
        var reduction = PlayerDamageReduction(player, stats, hit: false);
        var split = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(DamageType.Fire, 1, 1), Get);
        int life = 0;
        foreach (var (type, portion) in split.Components)
        {
            double raw = exposure.Guarded[(int)type] * portion.Min;
            if (raw <= 0 || immune.Contains(type)) continue;
            int loss = TakeSelfDotComponent(player, type, raw, now, stats, Get, reduction,
                ref exposure.Carry[(int)type], ref exposure.Bypass);
            life = ActorScale.Saturate((long)life + loss);
        }
        Array.Clear(exposure.Guarded);
        life = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, life, now, Get);
        player.PlayerLife = VaalImmortalCallLife(player, (uint)Math.Max(0, (long)player.PlayerLife - life), now);
        if (player.PlayerLife == 0) { player.InvalidateIncomingHits(); RecordHardcoreDeath(player); }
        return life;
    }

    public static CarriedHerEmbrace? CaptureHerEmbrace(Player player, double at)
    {
        var state = HerEmbraceOf(player); SettleHerEmbrace(player, state, at);
        return state.Hosts.Length > 0 && (state.Until > at || state.Exposure.Pending)
            ? new([.. state.Hosts], Math.Max(0, state.Until - at) * state.ExpiryRate, state.Pending, state.TakenCarry, state.BypassCarry)
            { Guarded = [.. state.Exposure.Guarded], TypedCarry = [.. state.Exposure.Carry] } : null;
    }
    public static void RestoreHerEmbrace(Player player, CarriedHerEmbrace value, double at)
    {
        var state = HerEmbraceOf(player); state.Clear();
        state.Rules = CombatLifetime; state.Epoch = player.ProjectileEpoch; state.Hosts = [.. value.Hosts];
        state.At = at; state.Until = at + value.Seconds;
        if (value.Guarded is not null) value.Guarded.CopyTo(state.Exposure.Guarded, 0);
        else state.Pending = value.Pending;
        if (value.TypedCarry is not null) value.TypedCarry.CopyTo(state.Exposure.Carry, 0);
        else state.TakenCarry = value.TakenCarry;
        state.BypassCarry = value.BypassCarry;
    }
    public static void RetireHerEmbrace(Player player)
    {
        if (!HerEmbraces.TryGetValue(player, out var state)) return;
        state.Clear();
        foreach (ushort buff in state.Retired) player.RetiredResourceBuffs.Add((player.Id, buff));
        state.Retired.Clear();
    }
    public static Task SendHerEmbrace(Player player) =>
        SendWorldRecords(player, player.Id, () => HerEmbracePresentation(player));
    public static byte[][]? HerEmbracePresentation(Player player)
    {
        CharacterStatSources(player);
        var state = HerEmbraceOf(player);
        state.Retired.Clear();
        double now = ResourceEffectsTime(player);
        bool active = now < state.Until && state.Hosts.Length > 0 && !player.LeavingArea;
        if (!active) player.Area.Buffs.Clear(player.Id, HerEmbraceBuffRow, player.Id);
        else player.Area.Buffs.Keep(player.Id, HerEmbraceBuff(player, state, now));
        return null;
    }

    static Buff HerEmbraceBuff(Player player, HerEmbraceState state, double now) =>
        new(HerEmbraceBuffRow, player.Id, U68: Buff.Seconds(state.Until - now));
}
