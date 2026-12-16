using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Program;

public static partial class Game
{
    sealed class BloodState
    {
        public readonly List<double> Stacks = new(10);
        public readonly double[] Guarded = new double[5];
        public double Started, Until, Settled, Carry, ProtectedUntil, BuffUntil, ExpiryRate = 1;
        public ushort? Buff;
        public double[]? ShiftedCarry;

        public void Settle(Player player, double now)
        {
            if (now <= Settled) return;
            double end = Math.Min(now, Until);
            double dps = Stacks.Sum();
            if (end > Settled && dps > 0)
                foreach (var type in DamageTypes.ConversionOrder)
                    Guarded[(int)type] += GuardDamageOverTime(player, type).Seconds(Settled, end) * dps;
            Settled = now;
            if (now >= Until) Stacks.Clear();
        }
    }

    static readonly RuleTable<Player, BloodState> Blood = new();
    static readonly string[] CorruptedBloodOnHitDpsInputs = ["phys_per_min", "hit_min", "hit_max", "avg_hit_pct_per_min"];

    /// <summary>The Corrupted Blood a monster skill applies, from its stats: <see cref="CorruptedBloodOnHit.From"/>'s reader,
    /// plus the stack count the blood-projectile family leaves out. Those rows (EssenceBloodProjectileNova — Greed's essence
    /// daemons — and the BellyTotem/Breach/Vaal bonespires) declare a duration and a per-stack percentage but no count, and
    /// apply one stack; a duration with no damage source is still not a Corrupted Blood skill.</summary>
    public static CorruptedBloodOnHit? CorruptedBloodFor(Func<uint, int> stat)
    {
        if (CorruptedBloodOnHit.From(stat) is { } declared) return declared;
        int duration = stat(Stat.CorruptedBloodOnHitDuration);
        int perStack = stat(Stat.CorruptedBloodOnHitPctAverageDamageToDealPerMinutePerStack);
        return duration > 0 && perStack > 0 ? new(1, duration / 1000d, 0, perStack) : null;
    }

    public static void ApplyCorruptedBloodOnHit(Player player, MonsterAttack attack, DamagePacket hit,
        bool blocked, double now, IReadOnlyDictionary<uint, int> stats) =>
        ApplyCorruptedBloodOnHit(player, attack.CorruptedBlood, hit, blocked, now, stats);

    static void ApplyCorruptedBloodOnHit(Player player, CorruptedBloodOnHit? blood, DamagePacket hit,
        bool blocked, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (blood is not { Seconds: > 0 } skill || blocked || player.Immune || player.PlayerLife == 0
            || player.Closed || player.LeavingArea || InGracePeriod(player)) return;
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (Get(Stat.CannotBeInflictedByCorruptedBlood) != 0 || Get(Stat.ImmuneToCorruptedBlood) != 0
            || Get(Stat.BaseCannotBeDamaged) != 0) return;
        double dps = skill.PhysicalPerMinute / 60d
            + (hit.MinTotal + hit.MaxTotal) * .5 * skill.AverageHitPercentPerMinute / 6000d;
        if (Quantities.HasOverrides)
            dps = Quantities.OfDouble("corrupted_blood_on_hit_dps", dps, CorruptedBloodOnHitDpsInputs,
                [skill.PhysicalPerMinute, hit.MinTotal, hit.MaxTotal, skill.AverageHitPercentPerMinute], LeagueFor(player));
        if (dps <= 0 || RandomRolls.Chance(Get(Stat.AvoidCorruptedBloodPctChance), 100, player.IncomingHitRandom)) return;
        var state = Blood.GetValue(player, _ => new());
        state.Settle(player, now);
        if (now < state.ProtectedUntil || state.Stacks.Count >= 5 && Get(Stat.CannotGainCorruptedBloodWhileYouHaveAtLeast5Stacks) != 0) return;
        if (state.Stacks.Count == 0) state.Started = now;
        for (int i = 0; i < Math.Min(10, skill.Stacks); i++)
        {
            if (state.Stacks.Count < 10) state.Stacks.Add(dps);
            else
            {
                int weakest = state.Stacks.IndexOf(state.Stacks.Min());
                if (state.Stacks[weakest] >= dps) break;
                state.Stacks[weakest] = dps;
            }
        }
        state.ExpiryRate = RecipientEffectTime.Rate(2, Get);
        state.Until = now + skill.Seconds / state.ExpiryRate;
        BloodIcon(player, state, now);
    }

    static void ApplyCorruptingRetaliationLocked(Player player, SpawnedMonster monster, double now)
    {
        if (monster.Effects[Stat.BaseCorruptBloodWhenHitPctAverageDamageToDealPerMinutePerStack] is not (> 0 and var power)
            || monster.Effects[Stat.CorruptedBloodOnHitDuration] is not (> 0 and var duration)
            || monster.Variety is not { } variety || Monsters.BaseDamage(variety, monster.Level) is not { } damage) return;
        ApplyCorruptedBloodOnHit(player, new CorruptedBloodOnHit(1, duration / 1000d, 0, power),
            DamagePacket.Of(DamageType.Physical, damage.Min, damage.Max), false, now, CharacterPlayerStats(player));
    }

    static void BloodIcon(Player player, BloodState state, double now)
    {
        if (state.Stacks.Count == 0)
        {
            if (state.Buff is ushort previous)
                player.Minions.OutputQueue.Add(new(InstanceEntities.RemoveBuff(player.Id, previous), "player corrupted blood ends", WorldId: player.Id));
            state.Buff = null;
            state.BuffUntil = 0;
            return;
        }
        bool replace;
        ushort buff;
        if (state.Buff is ushort existing && now < state.BuffUntil)
        {
            replace = true;
            buff = existing;
        }
        else
        {
            replace = false;
            if (state.Buff is ushort stale)
                player.Minions.OutputQueue.Add(new(InstanceEntities.RemoveBuff(player.Id, stale), "player corrupted blood ends", WorldId: player.Id));
            buff = player.NextBuff++;
        }
        state.Buff = buff;
        state.BuffUntil = state.Until;
        player.Minions.OutputQueue.Add(new(InstanceEntities.AddBuff(player.Id, buff, 238,
            sourceId: 0, sourceSkill: 0, values: null,
            u68: BitConverter.SingleToUInt32Bits((float)(state.Until - now)), f6c: null, visual: null,
            activeSkill: null, auraSource: false, displayState: null, stacks: (ushort)state.Stacks.Count,
            u82: null, list: null, replace: replace),
            $"player corrupted blood ({state.Stacks.Count})", WorldId: player.Id));
    }

    internal static int CorruptedBloodStacks(Player player, double now) =>
        (Blood.TryGetValue(player, out var state) && now < state.Until ? state.Stacks.Count : 0)
        + DominusEncounter.BloodRainStacks(player);

    internal static bool CorruptedBloodProtected(Player player, double now) =>
        Blood.TryGetValue(player, out var state) && now < Volatile.Read(ref state.ProtectedUntil);

    /// <summary>Active Corrupted Blood stacks, base DPS, and expiry time on the player.</summary>
    public static (int Stacks, double Dps, double Until) PlayerCorruptedBloodInfo(Player player, double now) =>
        Blood.TryGetValue(player, out var state) && now < state.Until && state.Stacks.Count > 0
            ? (state.Stacks.Count, state.Stacks.Sum(), state.Until)
            : default;

    internal static void RemoveCorruptedBlood(Player player, double now, double protection)
    {
        if (CorruptedBloodStacks(player, now) == 0) return;
        var state = Blood.GetValue(player, _ => new());
        state.Settle(player, now);
        state.Stacks.Clear();
        state.Until = now;
        Volatile.Write(ref state.ProtectedUntil, Math.Max(state.ProtectedUntil, now + protection));
        DominusEncounter.ClearBloodRain(player, resetInterval: false);
        BloodIcon(player, state, now);
    }

    public static void ClearCorruptedBlood(Player player)
    {
        if (!Blood.TryGetValue(player, out var state)) return;
        state.Stacks.Clear();
        BloodIcon(player, state, 0);
        Blood.Remove(player);
    }

    static int AdvanceCorruptedBlood(Player player, BloodState state, double now, IReadOnlyDictionary<uint, int> stats,
        bool physicalImmune, double letheFactor, HashSet<DamageType>? shiftedImmunities)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        state.Settle(player, now);
        bool immune = Get(Stat.ImmuneToCorruptedBlood) != 0;
        if (immune) state.Stacks.Clear();
        if (state.Stacks.Count == 0)
        {
            if (state.Buff.HasValue) BloodIcon(player, state, now);
        }
        else
        {
            double rate = RecipientEffectTime.Rate(2, Get);
            if (rate != state.ExpiryRate)
            {
                state.Until = RecipientEffectTime.RetimedDeadline(state.Until, now, state.ExpiryRate, rate);
                state.ExpiryRate = rate;
                BloodIcon(player, state, now);
            }
        }
        double damage = state.Guarded[(int)DamageType.Physical];
        Span<double> guarded = stackalloc double[5];
        state.Guarded.CopyTo(guarded);
        Array.Clear(state.Guarded);
        bool unaffected = Get(Stat.UnaffectedByCorruptedBlood) != 0
            || Get(Stat.UnaffectedByCorruptedBloodWhileLeeching) != 0 && Get(Stat.IsLeeching) != 0;
        double takenFactor = 0;
        if (immune || unaffected || physicalImmune || player.Immune || InGracePeriod(player) || Get(Stat.BaseCannotBeDamaged) != 0)
        {
            damage = state.Carry = 0;
            state.ShiftedCarry = null;
        }
        else
        {
            takenFactor = PlayerAilmentDamageTakenFactor(player, now, 0) * letheFactor;
            damage *= takenFactor;
        }
        if (state.Stacks.Count == 0 && now >= state.ProtectedUntil) Blood.Remove(player);
        if (shiftedImmunities is not null)
        {
            bool anyGuarded = false;
            for (int i = 0; i < guarded.Length; i++)
                if (guarded[i] > 0) { anyGuarded = true; break; }
            // Settle already integrated each destination's guard window. Only mitigation and resource routing remain.
            return takenFactor <= 0 || !anyGuarded ? 0 : ApplyShiftedOverTimeDamageLocked(player, DamageType.Physical, takenFactor,
                now, now, stats, shiftedImmunities, out _, out _, typedCarry: state.ShiftedCarry ??= new double[5],
                guarded: guarded);
        }
        if (damage > 0) damage *= MonsterPrideTakenFactorLocked(player, now) * TypedDotFinalFactor(DamageType.Physical, Get);
        int whole = PlayerTakenOverTime(player, damage, Get, ref state.Carry,
            IncomingResourceDefences.LessTakenPct(player.Pools, Get),
            typedIncreasedPct: TypedDotIncreasedPct(DamageType.Physical, Get)
                + (player.Walk.Moving(now) ? Get(Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving) : 0),
            reductionPct: ChargeEffects.Reduction(Get).Physical, finalTakenPct: Get(IncomingResourceDefences.UnhingedSaneDamageFinal));
        return DamagePlayerNonChaosOverTime(player, DamageType.Physical, whole, now, Get);
    }
}
