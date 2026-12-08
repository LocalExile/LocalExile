using GameServer.Core.World;

public static partial class Game
{
    const string SpiritBurstEffect = "SpiritBurst";
    const ushort SpiritChargeBuffRow = 31;
    const double SpiritChargeSeconds = 10;
    static readonly RuleTable<Player, SpiritChargeState> SpiritCharges = new();

    sealed class SpiritChargeState
    {
        public int Held;
        public double Until;
        public int PendingRecoveryCharges;
    }

    static int SpiritChargeLimit(int maximum, int perJewel, int jewels) =>
        (int)Math.Clamp((long)maximum + (long)perJewel * jewels, 0, ushort.MaxValue);

    static int SpiritChargeLimit(IReadOnlyDictionary<uint, int> stats) =>
        SpiritChargeLimit(stats.GetValueOrDefault(Stat.MaximumSpiritCharges),
            stats.GetValueOrDefault(Stat.MaximumSpiritChargesPerAbyssJewelEquipped),
            stats.GetValueOrDefault(Stat.NumberOfAbyssJewels));

    static void ChangeSpiritCharges(Player player, SpiritChargeState state, int held, double at, bool expiresOrConsumed = false)
    {
        if (expiresOrConsumed && held < state.Held && player.PlayerLife > 0)
            state.PendingRecoveryCharges = ActorScale.Saturate((long)state.PendingRecoveryCharges + state.Held - held);
        state.Held = held;
        if (held == 0) player.Area.Buffs.Clear(player.Id, SpiritChargeBuffRow, player.Id);
        else player.Area.Buffs.Set(player.Id, new(SpiritChargeBuffRow, player.Id,
            Stacks: (ushort)held, U68: Buff.Seconds(state.Until - at)));
        MarkPlayerStats(player, PlayerStatStep.SpiritCharges);
    }

    static bool RecoverFromSpiritChargesLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (!SpiritCharges.TryGetValue(player, out var state)) return false;
        if (state.Held > 0 && now >= state.Until)
            ChangeSpiritCharges(player, state, 0, now, expiresOrConsumed: true);
        int count = state.PendingRecoveryCharges;
        state.PendingRecoveryCharges = 0;
        if (count == 0 || player.PlayerLife == 0) return false;

        int Get(uint key) => stats.GetValueOrDefault(key);
        uint before = player.PlayerLife;
        int life = Get(Stat.GainPctLifeWhenSpiritChargeExpiresOrConsumed);
        if (life > 0 && !LifeRecovery.NonLeechBlocked(Get))
        {
            var leech = LeechOf(player);
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, Math.Floor(player.PlayerMaxLife * (double)life * count / 100),
                ref leech.LifeInstantCarry, minimum: 1);
        }
        int shield = Get(Stat.GainPctEsWhenSpiritChargeExpiresOrConsumed);
        if (shield > 0 && !ShieldRecoupBlocked(Get))
            player.EnergyShield.Gain(Math.Floor(player.EnergyShield.Maximum * (double)shield * count / 100),
                EnergyShieldCapForKeystones(player, player.EnergyShield.Maximum, stats));
        TrimLeechLocked(player);
        return player.PlayerLife != before;
    }

    static void ClearSpiritChargesOnDeath(Player player)
    {
        if (SpiritCharges.TryGetValue(player, out var state))
        {
            state.PendingRecoveryCharges = 0;
            if (state.Held > 0) ChangeSpiritCharges(player, state, 0, AreaTime(player));
        }
    }

    static void SpiritChargeOnKill(Player player, double at)
    {
        var stats = StatSourceValues(player);
        int cap = SpiritChargeLimit(stats);
        if (cap == 0 || !RandomRolls.Chance(stats.GetValueOrDefault(Stat.GainSpiritChargeOnKillPctChance), 100, AreaRng(player))) return;
        var state = SpiritCharges.GetOrCreateValue(player);
        if (state.Held > 0 && at >= state.Until)
            ChangeSpiritCharges(player, state, 0, at, expiresOrConsumed: true);
        state.Until = at + SpiritChargeSeconds;
        ChangeSpiritCharges(player, state, Math.Min(cap, state.Held + 1), at);
    }

    static void LoseSpiritChargesOnSavageHitLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0 || stats.GetValueOrDefault(Stat.LoseSpiritChargesOnSavageHitTaken) == 0
            || !SpiritCharges.TryGetValue(player, out var state) || state.Held == 0 || now >= state.Until) return;
        ChangeSpiritCharges(player, state, 0, now);
    }

    static void SpiritBurstOnSkillUse(Player player, (int X, int Y) aim, double at)
    {
        if (!SpiritCharges.TryGetValue(player, out var state) || state.Held == 0 || !CurrentGameWork
            || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)) return;
        using var mutation = ProjectileMutation(player, advance: false);
        int held = at < state.Until ? Math.Min(state.Held, SpiritChargeLimit(StatSourceValues(player))) : 0;
        if (held != state.Held) ChangeSpiritCharges(player, state, held, at, expiresOrConsumed: at >= state.Until);
        if (held == 0) return;

        int effect = SkillsFor(player).EffectRow(SpiritBurstEffect);
        var skill = GemSkillEffects(player).FirstOrDefault(gem => gem.Effect == effect);
        if (skill.Name is null || GemSkillInstanceDisabled(player, effect, skill.Id, triggered: true) is not null) return;
        var gem = SupportedSkill(player, skill.Id);
        if (!RandomRolls.Chance(gem.Stats.GetValueOrDefault(Stat.TriggerOnSkillUsePctIfYouHaveASpiritCharge), 100, AreaRng(player))) return;
        var session = ProjectilesFor(player);
        int epoch = player.ProjectileEpoch;
        var rules = CombatLifetime;
        bool Current() => session.Active && CurrentGameWork && player.ProjectileActive(epoch)
            && ReferenceEquals(rules, CombatLifetime) && !player.Paused && player.PlayerLife > 0
            && player.PendingTransfer is null && SameTriggerSource(gem, SupportedSkill(player, skill.Id));
        var release = PrepareTriggeredPayload(player, session, skill.Id, aim, Current);
        if (release is null || !PayMana(player, skill.Id, out uint mana, out uint life, 100, triggered: true)) return;
        ChangeSpiritCharges(player, state, held - 1, at, expiresOrConsumed: true);
        release();
        if (mana > 0 || life > 0) session.Enqueue(() => SendSkillCost(player, life, "Spirit Burst cost"));
    }

    static readonly uint[] SpiritChargeGainStats =
    [
        Stat.PhysicalDamagePctToAddAsFire,
        Stat.PhysicalDamagePctToAddAsCold,
        Stat.PhysicalDamagePctToAddAsLightning,
    ];

    static void ApplySpiritChargeStats(Player player, StatMap stats)
    {
        int cap = SpiritChargeLimit(stats);
        if (cap > 0) stats[Stat.MaximumSpiritCharges] = cap;
        if (!SpiritCharges.TryGetValue(player, out var state) || state.Held == 0) return;
        double now = AreaTime(player);
        int held = player.PlayerLife == 0 || now >= state.Until ? 0 : Math.Min(state.Held, cap);
        if (held != state.Held) ChangeSpiritCharges(player, state, held, now, expiresOrConsumed: now >= state.Until);
        if (held == 0) return;
        StatsChangeIn(state.Until - now);
        stats[Stat.CurrentSpiritCharges] = held;
        long gain = (long)held * stats.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsEachElementPerSpiritCharge);
        if (gain == 0) return;
        foreach (uint type in SpiritChargeGainStats)
            stats[type] = ActorScale.Saturate(stats.GetValueOrDefault(type) + gain);
    }
}
