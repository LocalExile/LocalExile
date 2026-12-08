using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed record BearSnare(double RootUntil, double Until, int Slow, int Taken);
    sealed class BearSnares
    {
        public readonly List<BearSnare> Effects = [];
        public ushort Buff;
        public bool RootShown;
        public double ShownUntil;
        // The monster AI has stopped the walk a new hold found (BearTrapHoldStarts).
        public bool HoldHandled;
    }
    static readonly RuleTable<SpawnedMonster, BearSnares> BearTraps = new();

    internal const int MapBossBearTrap = 2106;
    const int BaseBearTrap = 2101;
    const ushort BearTrapRootBuff = 162, BearTrapSlowBuff = 163, BearTrapTakenBuff = 164;
    static readonly IReadOnlyDictionary<uint, int> BearTrapRootStats = new Dictionary<uint, int>
        { [Stat.NoMovementSpeed] = 1 };

    sealed class PlayerBearSnare(object area, uint caster, BearSnare effect)
    {
        public readonly object Area = area;
        public readonly uint Caster = caster;
        public readonly BearSnare Effect = effect;
        public bool Applied;
        public int ShownSlow;
    }

    static readonly RuleTable<Player, PlayerBearSnare> PlayerBearTraps = new();

    internal static (int Slow, int Taken, double Tail) MonsterBearTrapProfile(SkillCatalog catalog, byte level)
    {
        var trap = GolemData.Skill(catalog, MapBossBearTrap, level).Stats;
        // MonsterBearTrapMapBoss shares the active skill but omits these entries from its stat set.
        var common = GolemData.Skill(catalog, BaseBearTrap, 1).Stats;
        int Get(uint stat) => trap.TryGetValue(stat, out int value) ? value : common.GetValueOrDefault(stat);
        return (Math.Clamp(-Get(Stat.BearTrapMovementSpeedPlusPctFinal), 0, 100),
            Math.Max(0, Get(Stat.BearTrapDamageTakenPlusPctFromTrapsAndMines)),
            Math.Max(0, Get(Stat.BaseSkillEffectDuration)) / 1000d);
    }

    static void BearTrapPlayerHitLocked(Player player, uint caster, byte level, int damage, double now)
    {
        double root = BearTrapRootSeconds(damage, player.PlayerMaxLife);
        var (slow, taken, tail) = MonsterBearTrapProfile(SkillsFor(player), level);
        double rate = RecipientEffectTime.Rate(2, PlayerStatValues(player).GetValueOrDefault);
        double rootUntil = now + root / rate;
        if (PlayerBearTraps.TryGetValue(player, out var previous) && ReferenceEquals(previous.Area, player.Area))
            rootUntil = Math.Max(rootUntil, previous.Effect.RootUntil);
        PlayerBearTraps.AddOrUpdate(player, new(player.Area, caster, new(rootUntil, rootUntil + tail / rate, slow, taken)));
    }

    static async Task UpdatePlayerBearTrap(Player player)
    {
        if (!PlayerBearTraps.TryGetValue(player, out var state)) return;
        double now = AreaTime(player);
        if (!ReferenceEquals(state.Area, player.Area) || player.PlayerLife == 0 || state.Effect.Until <= now)
        {
            PlayerBearTraps.Remove(player);
            return;
        }
        if (!state.Applied)
        {
            state.Applied = true;
            await RemoveTimedPlayerDebuff(player, BearTrapSlowBuff);
            if (!Current()) return;
            await AddPlayerDebuff(player, BearTrapRootBuff, state.Caster, BearTrapRootStats,
                state.Effect.RootUntil - AreaTime(player), endsOnDeath: true);
            if (!Current()) return;
            await AddPlayerDebuff(player, BearTrapTakenBuff, state.Caster,
                new Dictionary<uint, int> { [Stat.DamageTakenFromTrapsAndMinesPlusPct] = state.Effect.Taken },
                state.Effect.Until - AreaTime(player), endsOnDeath: true);
        }

        if (!Current()) return;
        now = AreaTime(player);
        if (now < state.Effect.RootUntil || now >= state.Effect.Until) return;
        int slow = BearTrapSlowStep(SlowRemaining(state.Effect, now));
        if (slow == state.ShownSlow) return;
        state.ShownSlow = slow;
        await AddPlayerDebuff(player, BearTrapSlowBuff, state.Caster,
            new Dictionary<uint, int> { [Stat.BearTrapMovementSpeedPlusPctFinal] = -slow },
            state.Effect.Until - now, endsOnDeath: true);

        bool Current() => ReferenceEquals(state.Area, player.Area)
            && PlayerBearTraps.TryGetValue(player, out var current) && ReferenceEquals(current, state);
    }

    static double SlowRemaining(BearSnare effect, double now) => now < effect.RootUntil
        ? effect.Slow : effect.Slow * (effect.Until - now) / Math.Max(.001, effect.Until - effect.RootUntil);

    internal static int BearTrapSlowStep(double slow) => Math.Max(0, (int)Math.Ceiling(slow / 20 - 1e-9) * 20);

    public static double BearTrapRootSeconds(int damage, uint maximumLife) => maximumLife == 0 ? 0
        : 15 * Math.Min(1d / 3, Math.Max(0, damage) / (double)maximumLife);

    public static void BearTrapOnHitLocked(SpawnedMonster monster, int damage, double now,
        Func<uint, int> player, Func<uint, int> own)
    {
        if (monster.Dead || monster.Life == 0 || monster.Invulnerable || damage <= 0) return;
        double rate = Math.Max(.01, monster.RecipientDebuffRate);
        double root = BearTrapRootSeconds(damage, monster.MaxLife)
            * SkillDurationModifiers.Seconds(1000, player, own) / rate;
        double tail = SkillDurationModifiers.Seconds(own(Stat.BaseSkillEffectDuration), player, own) / rate;
        var state = BearTraps.GetOrCreateValue(monster);
        state.Effects.RemoveAll(e => e.Until <= now);
        state.Effects.Add(new(now + root, now + root + tail,
            Math.Clamp(-own(Stat.BearTrapMovementSpeedPlusPctFinal), 0, 100),
            // The helmet enchantment's additional increase is the player's (Mods EnchantmentBearTrapDamageTaken1/2).
            Math.Max(0, own(Stat.BearTrapDamageTakenPlusPctFromTrapsAndMines)
                + player(Stat.BearTrapAdditionalDamageTakenPlusPctFromTrapsAndMines))));
        // This holds walking only. No flinch, stun, action-speed change or phase grace is introduced. The walk under way
        // is stopped by the monster AI (BearTrapHoldStarts), as the client's is.
        if (monster.Effects[Stat.MovementSpeedCannotBeReducedBelowBase] <= 0)
        {
            monster.Walk.BlockMovementUntil(now + root, now);
            state.HoldHandled = false;
        }
    }

    /// <summary>True once per new hold, for the monster AI to stop the walk or chase under way as it does a freeze's.</summary>
    public static bool BearTrapHoldStarts(SpawnedMonster monster, double now)
    {
        if (!monster.Walk.MovementBlocked(now) || !BearTraps.TryGetValue(monster, out var state) || state.HoldHandled) return false;
        state.HoldHandled = true;
        return true;
    }

    public static double BearTrapWalkFactor(SpawnedMonster monster, double now)
    {
        if (monster.Effects[Stat.MovementSpeedCannotBeReducedBelowBase] > 0
            || !BearTraps.TryGetValue(monster, out var state)) return 1;
        double slow = state.Effects.Where(e => e.Until > now)
            .Select(e => SlowRemaining(e, now))
            .DefaultIfEmpty().Max();
        // In 20% steps: each step is a stats message that re-lays the client's walk from its cell (07, the lockstep tick),
        // and 5% steps (16 in 3 s) made a predictive client's monster visibly jitter (live 2026-11-19).
        return Math.Max(.01, 1 - BearTrapSlowStep(slow) / 100d);
    }

    public static int BearTrapDamageTaken(SpawnedMonster monster, double now) =>
        BearTraps.TryGetValue(monster, out var state)
            ? state.Effects.Where(e => e.Until > now).Select(e => e.Taken).DefaultIfEmpty().Max() : 0;

    static void BearTrapChangesLocked(Player player, uint id, SpawnedMonster monster, double now,
        List<(byte[] Packet, string Log)> packets)
    {
        if (!BearTraps.TryGetValue(monster, out var state)) return;
        state.Effects.RemoveAll(e => e.Until <= now || monster.Dead || monster.Life == 0);
        bool root = monster.Effects[Stat.MovementSpeedCannotBeReducedBelowBase] <= 0
            && state.Effects.Any(e => e.RootUntil > now);
        double until = state.Effects.Select(e => root ? e.RootUntil : e.Until).DefaultIfEmpty().Max();
        if (state.Buff != 0 && (until != state.ShownUntil || root != state.RootShown))
        {
            packets.Add((InstanceEntities.RemoveBuff(id, state.Buff), "Bear Trap debuff changes"));
            state.Buff = 0;
        }
        if (until > now && state.Buff == 0)
        {
            state.RootShown = root; state.ShownUntil = until;
            packets.Add((InstanceEntities.AddBuff(id, state.Buff = player.NextBuff++, root ? (ushort)162 : (ushort)163,
                player.Id, u68: BitConverter.SingleToUInt32Bits((float)(until - now))), "Bear Trap debuff"));
        }
        if (state.Effects.Count == 0) BearTraps.Remove(monster);
    }
}
