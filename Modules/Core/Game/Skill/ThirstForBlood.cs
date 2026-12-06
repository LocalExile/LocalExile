using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string ThirstForBloodEffect = "ThirstForBlood";
    // BuffDefinitions rows verified in data/client.db:
    // 1712 = vampiric_icon_buff (Visual=1506, Stats=['vampiric_icon_bleeding_damage_+%_final']),
    // 1698 = vampiric_icon_stack (invisible, Stats=['base_life_regeneration_rate_per_minute']).
    public const ushort ThirstForBloodBuffRow = 1712;
    public const ushort ThirstForBloodStackBuffRow = 1698;
    public const int ThirstForBloodBeamRadius = 60;

    sealed class ThirstForBloodState
    {
        public bool Active;
        public ushort SkillId;
        public int Effect;
        public uint HostId;
        public int ReservationPercent;
        public int EfficiencyPct;
        public int MaxTargets;
        public int RegenPerMinutePerEnemy;
        public int BleedingMorePct;
        public int LastAffectedTargets = -1;
        public bool PresentedActive;
    }

    static readonly RuleTable<Player, ThirstForBloodState> ThirstForBloodStates = new();

    /// <summary>Whether the player currently has Thirst for Blood toggled on.</summary>
    public static bool ThirstForBloodActive(Player player) =>
        ThirstForBloodStates.TryGetValue(player, out var state) && state.Active;

    static int ThirstForBloodReservedLife(Player player)
    {
        if (!ThirstForBloodStates.TryGetValue(player, out var state) || !state.Active) return 0;
        return PetrifiedBlood.Required(player.Pools.Life, player.Pools.LifeReservationEfficiencyPct,
            state.ReservationPercent, state.EfficiencyPct);
    }

    static int CountThirstForBloodTargetsLocked(Player player, ThirstForBloodState state, double now, out double nextExpiry)
    {
        nextExpiry = double.PositiveInfinity;
        if (!state.Active || player.PlayerLife == 0 || InTown(player) || player.Area is null) return 0;
        int cap = Math.Max(0, state.MaxTargets);
        if (cap == 0) return 0;
        var origin = player.Walk.Position(now);
        int count = 0;
        foreach (var (_, monster) in player.Area.MonstersNear(origin, ThirstForBloodBeamRadius))
        {
            if (monster is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null }) continue;
            if (!monster.Bleeds.IgnitedAt(now)) continue;
            if (Dist(origin, monster.Walk.Position(now)) > ThirstForBloodBeamRadius) continue;
            nextExpiry = Math.Min(nextExpiry, monster.Bleeds.Until);
            if (++count >= cap) return cap;
        }
        return count;
    }

    /// <summary>Current number of nearby bleeding enemies tethered by Thirst for Blood.</summary>
    public static int ThirstForBloodTargetCount(Player player, double now) =>
        ThirstForBloodStates.TryGetValue(player, out var state) && state.Active
            ? CountThirstForBloodTargetsLocked(player, state, now, out _)
            : 0;

    static bool ThirstForBloodSourceAvailable(Player player, ThirstForBloodState state) =>
        !player.Closed && !player.LeavingArea && !player.RageRetired && player.PlayerLife > 0 && !InTown(player)
        && PlayerSkillSourcesLocked(player).Any(s => s.Active && s.Id == state.SkillId
            && s.WornGrant is { EffectId: ThirstForBloodEffect } grant && grant.Host == state.HostId
            && !IsInactive(player, grant.Host));

    static void ReconcileThirstForBloodReservationLocked(Player player)
    {
        if (!ThirstForBloodStates.TryGetValue(player, out var state) || !state.Active) return;
        if (!ThirstForBloodSourceAvailable(player, state)
            || SupportedReservationCost(player, state.SkillId) is not { } reservation)
        {
            SuspendThirstForBloodLocked(player, state);
            return;
        }
        var context = ReservationContext(player, state.SkillId);
        int percent = reservation.LifePercent > 0 ? reservation.LifePercent : reservation.ManaPercent;
        if (percent != state.ReservationPercent || context.Efficiency != state.EfficiencyPct)
            SuspendThirstForBloodLocked(player, state);
    }

    static void SuspendThirstForBloodLocked(Player player, ThirstForBloodState state)
    {
        if (!state.Active) return;
        state.Active = false;
        state.LastAffectedTargets = -1;
        if (player.Area is not null)
        {
            player.Area.Buffs.Clear(player.Id, ThirstForBloodBuffRow, player.Id);
            player.Area.Buffs.Clear(player.Id, ThirstForBloodStackBuffRow, player.Id);
        }
        state.PresentedActive = false;
        player.AuraStatsDirty = true;
        MarkPlayerStats(player, PlayerStatStep.Auras);
    }

    internal static void ClearThirstForBlood(Player player)
    {
        if (!ThirstForBloodStates.TryGetValue(player, out var state)) return;
        SuspendThirstForBloodLocked(player, state);
        ThirstForBloodStates.Remove(player);
    }

    internal static void ClearAllThirstForBlood()
    {
        foreach (var (player, _) in ThirstForBloodStates) ClearThirstForBlood(player);
    }

    public static async Task<bool> ToggleThirstForBlood(Player player, ushort skillId, int effect, string name,
        SkillCatalog.ReservationCost reservation)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)
            || EternalBlessingDisables(player, skillId) || CastingSpell(player, effect) && SpellsDisabled(player))
            return false;

        var state = ThirstForBloodStates.GetOrCreateValue(player);
        bool started;
        if (state.Active)
        {
            SuspendThirstForBloodLocked(player, state);
            started = false;
        }
        else
        {
            var gem = SupportedSkill(player, skillId);
            if (gem.WornGrant is not { EffectId: ThirstForBloodEffect } grant || IsInactive(player, grant.Host))
                return false;
            var context = ReservationContext(player, skillId);
            int reservationPct = reservation.LifePercent > 0 ? reservation.LifePercent : reservation.ManaPercent;
            if (!ReservationBudgetFits(player, reservationPct, reservesLife: true, context.Efficiency))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {name}: insufficient unreserved life");
                return false;
            }
            state.Active = true;
            state.SkillId = skillId;
            state.Effect = effect;
            state.HostId = grant.Host;
            state.ReservationPercent = reservationPct;
            state.EfficiencyPct = context.Efficiency;
            state.MaxTargets = gem.Stats.GetValueOrDefault(Stat.VampiricIconMaxBleedingBeamTargets);
            state.RegenPerMinutePerEnemy = gem.Stats.GetValueOrDefault(Stat.SkillLifeRegenerationPerMinutePerAffectedEnemy);
            state.BleedingMorePct = gem.Stats.GetValueOrDefault(Stat.VampiricIconBleedingDamagePlusPctFinal);
            state.LastAffectedTargets = -1;
            ClampReservedResources(player);
            started = true;
        }

        player.AuraStatsDirty = true;
        MarkPlayerStats(player, PlayerStatStep.Auras);
        PresentStats(player);
        PresentNearby(player);
        int reservedLife = ReservedLife(player);
        Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {name}: {(started ? "on" : "off")}, reserved life {reservedLife}/{player.Pools.Life}");
        await SendOwnAuraChanges(player);
        await SendWorldRecord(player, player.Id, InstanceProtocol.LifeUpdate(player.Id, player.PlayerLife, (uint)reservedLife),
            $"0x01b1 player life {player.PlayerLife}/{player.Pools.Life}, {reservedLife} reserved (Thirst for Blood {(started ? "on" : "off")})");
        await SendThirstForBlood(player);
        return true;
    }

    static void ApplyThirstForBloodStats(Player player, StatMap stats)
    {
        if (!ThirstForBloodStates.TryGetValue(player, out var state) || !state.Active) return;
        if (!ThirstForBloodSourceAvailable(player, state))
        {
            SuspendThirstForBloodLocked(player, state);
            return;
        }
        if (state.BleedingMorePct != 0)
            stats[Stat.VampiricIconBleedingDamagePlusPctFinal] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.VampiricIconBleedingDamagePlusPctFinal) + state.BleedingMorePct);

        double now = AreaTime(player);
        int targets = CountThirstForBloodTargetsLocked(player, state, now, out double nextExpiry);
        if (double.IsFinite(nextExpiry) && nextExpiry > now) StatsChangeAt(nextExpiry, () => AreaTime(player));
        state.LastAffectedTargets = targets;
        if (targets > 0 && state.RegenPerMinutePerEnemy > 0)
        {
            long regen = (long)targets * state.RegenPerMinutePerEnemy;
            stats[Stat.BaseLifeRegenerationRatePerMinute] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.BaseLifeRegenerationRatePerMinute) + regen);
        }
    }

    static Task SendThirstForBlood(Player player) =>
        SendWorldRecords(player, player.Id, () => ThirstForBloodPresentationRecords(player));

    static byte[][]? ThirstForBloodPresentationRecords(Player player)
    {
        if (!ThirstForBloodStates.TryGetValue(player, out var state)) return null;
        if (!state.Active)
        {
            if (state.PresentedActive && player.Area is not null)
            {
                player.Area.Buffs.Clear(player.Id, ThirstForBloodBuffRow, player.Id);
                player.Area.Buffs.Clear(player.Id, ThirstForBloodStackBuffRow, player.Id);
                state.PresentedActive = false;
            }
            return null;
        }
        if (!CurrentGameWork || !ThirstForBloodSourceAvailable(player, state))
        {
            SuspendThirstForBloodLocked(player, state);
            return null;
        }

        double now = AreaTime(player);
        int targets = CountThirstForBloodTargetsLocked(player, state, now, out _);
        if (targets != state.LastAffectedTargets)
        {
            state.LastAffectedTargets = targets;
            MarkPlayerStats(player, PlayerStatStep.Auras);
        }

        player.Area.Buffs.Keep(player.Id, new(ThirstForBloodBuffRow, player.Id, state.SkillId));
        if (targets > 0)
            player.Area.Buffs.Keep(player.Id, new(ThirstForBloodStackBuffRow, player.Id, state.SkillId,
                Stacks: (ushort)targets));
        else
            player.Area.Buffs.Clear(player.Id, ThirstForBloodStackBuffRow, player.Id);
        state.PresentedActive = true;
        return null;
    }
}
