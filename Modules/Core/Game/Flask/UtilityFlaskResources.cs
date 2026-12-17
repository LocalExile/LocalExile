using GameServer.Core.World;

public static partial class Game
{
    static bool ApplyUtilityResourceEffectsLocked(Player player, IReadOnlyDictionary<uint, int> local,
        int spent, double now, double effectPower, Func<uint, int> character)
    {
        double rawLifeRecovery = 0;
        if (local.GetValueOrDefault(Stat.LocalUniqueFlaskInstantlyRecoversPctMaximumLife) is > 0 and var heal)
            rawLifeRecovery = Math.Floor(player.PlayerMaxLife * (double)heal * effectPower / 100);
        if (local.GetValueOrDefault(Stat.LocalFlaskLoseAllEnduranceChargesAndRecoverPctLifeForEachOnUse) is > 0 and var healPerCharge)
        {
            int consumed = SpendCharacterChargesOnFlaskUse(player, ChargeType.Endurance, int.MaxValue, now);
            if (consumed > 0 && player.PlayerLife > 0)
                rawLifeRecovery += Math.Floor(player.PlayerMaxLife * (double)consumed * healPerCharge / 100);
        }
        double toAllies = rawLifeRecovery > 0 ? AllyFlaskShare(character) : 0;
        if (toAllies > 0) ShareInstantLifeToAlliesLocked(player, rawLifeRecovery, toAllies, character, now);
        double lifeRecovery = LifeRecovery.NonLeechBlocked(character)
            ? 0 : Math.Floor(rawLifeRecovery * (1 - toAllies));
        if (lifeRecovery > 0 && player.PlayerLife > 0)
        {
            uint life = (uint)Math.Min(LifeCap(player), player.PlayerLife + lifeRecovery);
            if (life > player.PlayerLife)
            {
                player.PlayerLife = life;
                Automation(player).Packets.Add(new([], $"player life {life} (flask)", FlaskOutputPool.Life));
            }
        }
        return ApplyVaalSoulsOnFlaskUseLocked(player, local, spent, now);
    }

    static void AccrueUtilityFlaskDamage(Player player, double now, int? flaskChaosPerMinute = null) =>
        AccrueUtilityFlaskDamage(player.UtilityFlaskEffects, player.PlayerMaxLife, now, player, flaskChaosPerMinute);

    internal static void AccrueUtilityFlaskDamage(UtilityFlasks.Effects effects, uint maximumLife, double now,
        Player? player = null, int? flaskChaosPerMinute = null)
    {
        var progress = effects.SelfDamage;
        double from = progress.Through;
        if (now <= from) return;
        progress.Through = now;
        if (double.IsNaN(from)) return;
        if (player is not null && (effects.Any || HasLinkedPeerFlasks(player))
            && (flaskChaosPerMinute ?? PlayerStat(player, Stat.ChaosDamagePerMinuteWhileAffectedByFlask)) > 0)
        {
            if (effects.Any)
                foreach (var effect in effects.All())
                    progress.CoverFlaskInterval(Math.Max(from, effect.Started), Math.Min(now, effect.Ends));
            CoverLinkedPeerFlasks(player, from, now, progress);
        }
        if (!effects.HasSelfDamage) return;
        var active = effects.SelfDamageEffects();
        // Equal flask effects overlap at their strongest rate. Every start and expiry splits the elapsed interval.
        while (from < now)
        {
            int percentRate = 0, flatRate = 0;
            double next = now;
            foreach (var effect in active)
            {
                if (effect.Ends <= from) continue;
                if (effect.Started > from) next = Math.Min(next, effect.Started);
                else
                {
                    next = Math.Min(next, effect.Ends);
                    percentRate = Math.Max(percentRate, effect.SelfChaosDamageLifePctPerMinute);
                    flatRate = Math.Max(flatRate, effect.SelfChaosDamageFlatPerMinute);
                }
            }
            double perSecond = maximumLife * (double)percentRate / 6000 + flatRate / 60d;
            if (perSecond > 0)
            {
                progress.Pending += perSecond * (next - from);
                if (player is not null) progress.DamageIntervals.Add((from, next, perSecond));
            }
            from = next;
        }
    }

    static void ClearUtilityFlaskDamage(Player player, double now)
    {
        var progress = player.UtilityFlaskEffects.SelfDamage;
        progress.Through = now;
        progress.Pending = progress.TakenCarry = progress.BypassCarry = 0;
        progress.ClearFlaskCoverage();
        progress.DamageIntervals.Clear();
        Array.Clear(progress.TypedCarry);
    }

    static void AdvanceUtilityFlaskChaosDamageLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int flaskChaosPerMinute = stats.GetValueOrDefault(Stat.ChaosDamagePerMinuteWhileAffectedByFlask);
        AccrueUtilityFlaskDamage(player, now, flaskChaosPerMinute);
        var progress = player.UtilityFlaskEffects.SelfDamage;
        // The character's penalty applies once whenever at least one flask effect is active.
        var intervals = progress.DamageIntervals;
        if (flaskChaosPerMinute > 0)
            progress.TakeFlaskSeconds((start, end) => intervals.Add((start, end, flaskChaosPerMinute / 60d)));
        else progress.ClearFlaskCoverage();
        progress.Pending = 0;
        if (intervals.Count == 0) return;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        if (player.Closed || player.LeavingArea || player.Immune || InGracePeriod(player) || InTown(player)
            || HardcoreProgressBlocked(player) || Get(Stat.BaseCannotBeDamaged) != 0)
        {
            intervals.Clear();
            return;
        }
        // Retain actual coverage: a fire immunity expiring between two uses can protect
        // only the part of the shifted damage that overlaps its window.
        var immune = PlayerImmunities(player, stats);
        var split = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(DamageType.Chaos, 1, 1), Get);
        int life = 0;
        foreach (var (type, portion) in split.Components)
        {
            if (immune.Contains(type)) continue;
            var window = GuardDamageOverTime(player, type);
            double raw = 0;
            foreach (var (from, until, rate) in intervals)
                raw += rate * window.Seconds(from, until);
            if (raw <= 0) continue;
            ref double carry = ref (type == DamageType.Chaos ? ref progress.TakenCarry : ref progress.TypedCarry[(int)type]);
            int loss = TakeSelfDotComponent(player, type, raw * portion.Min, now, stats, Get,
                type == DamageType.Chaos ? default : PlayerDamageReduction(player, stats, hit: false),
                ref carry, ref progress.BypassCarry);
            life = ActorScale.Saturate((long)life + loss);
        }
        intervals.Clear();
        life = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, life, now, stats);
        player.PlayerLife = VaalImmortalCallLife(player, (uint)Math.Max(0, (long)player.PlayerLife - life), now);
        if (player.PlayerLife > 0) return;
        ClearUtilityFlaskDamage(player, now);
        player.InvalidateIncomingHits();
        RecordHardcoreDeath(player);
    }

    /// <summary>Grants life leech from incoming hit damage when <c>life_leech_on_damage_taken_%_permyriad</c> is active (e.g. Cinderswallow Urn).</summary>
    public static void LeechOnHitTakenLocked(Player player, int damageTaken, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int permyriad = stats.GetValueOrDefault(Stat.LifeLeechOnDamageTakenPctPermyriad);
        if (permyriad <= 0 || damageTaken <= 0 || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        ApplyOwnedLeechLocked(player, LeechOf(player), damageTaken * (permyriad / 10000d), 0, now);
    }
}
