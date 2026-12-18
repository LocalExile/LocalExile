using System.Globalization;

public static partial class Game
{
    static int MapSkillCostPerUse(Player player) =>
        MapModsOf(player)?.Get(Stat.MapPlayersCostPlusPctPerSkillUsedRecently) ?? 0;
    /// <summary>A map's stats that act on the players in it, as the player stats they are (GameEvents.PlayerStatSources):
    /// movement speed, debuff expiry and character size. ("Players cannot gain Flask Charges" and "no Experience" are hard
    /// blocks where charges and experience are gained.) Outside a map, or with none of them, the sources come back
    /// untouched.</summary>
    const int MapLethalityMaxStacks = 400;
    const double MapLethalityStackSeconds = 2;
    const ushort MapLethalityBuffRow = 2326;

    static int MapLethalityStacks(double now) => Math.Clamp((int)(now / MapLethalityStackSeconds), 0, MapLethalityMaxStacks);

    internal static Func<Player, double, Task>? MapLethalityTick(Player player) =>
        MapModsOf(player)?.Get(Stat.MapSupporterDangerousArea) > 0 ? ShowMapLethality : null;

    static Task ShowMapLethality(Player player, double _)
    {
        int stacks = MapLethalityStacks(AreaTime(player));
        if (stacks > 0) player.Area.Buffs.Keep(player.Id, new(MapLethalityBuffRow, player.Id, Stacks: (ushort)stacks));
        return Task.CompletedTask;
    }

    public static Dictionary<uint, int> MapPlayerStatSources(Player player, Dictionary<uint, int> sources)
    {
        if (MapModsOf(player) is not { } map) return sources;
        Dictionary<uint, int>? stats = null;
        void Add(uint playerStat, int value)
        {
            if (value == 0) return;
            stats ??= new(sources);
            stats[playerStat] = ActorScale.Saturate((long)stats.GetValueOrDefault(playerStat) + value);
        }
        Add(Stat.BaseMovementVelocityPlusPct, map.Get(Stat.MapPlayerMovementVelocityPlusPct));
        Add(Stat.BaseMovementVelocityPlusPct, map.Get(Stat.MapPlayersMovementSpeedPlusPct));
        Add(Stat.ActionSpeedPlusPctWhileChilled, map.Get(Stat.MapPlayersActionSpeedPlusPctWhileChilled));
        Add(Stat.FlaskRecoveryIsInstant, map.Get(Stat.MapPlayerFlaskRecoveryIsInstant));
        Add(Stat.Gain1RareMonsterModsOnKillFor20SecondsPct, map.Get(Stat.MapPlayersGain1RareMonsterModsOnKillFor20SecondsPct));
        Add(Stat.LifeRegenerationRatePerMinutePctPer25RampageStacks, map.Get(Stat.MapPlayerLifeRegenerationRatePerMinutePctPer25RampageStacks));
        Add(Stat.DamageTakenPlusPctWhileRampaging, map.Get(Stat.MapPlayerDamageTakenPlusPctWhileRampaging));
        if (map.Get(Stat.MapSupporterPlayersRandomMovementVelocityPlusPctFinalWhenHit) > 0 && player.Instance is { } instance)
            Add(Stat.MovementVelocityPlusPctFinalFromSupporterMapMod, RolledMapMovement(instance, MapMovementKey(player)));
        Add(Stat.DebuffTimePassedPlusPct, map.Get(Stat.MapDebuffTimePassedPlusPct));
        if (map.Get(Stat.MapSupporterDangerousArea) > 0)
        {
            int stacks = MapLethalityStacks(AreaTime(player));
            Add(Stat.BaseDamageTakenPlusPct, stacks);
            if (stacks < MapLethalityMaxStacks)
                StatsChangeAt((stacks + 1) * MapLethalityStackSeconds, () => AreaTime(player));
        }
        // Character size goes in through base_actor_scale_+%: the final actor_scale_+% is derived from it (ActorScale.Project).
        Add(Stat.BaseActorScalePlusPct, map.Get(Stat.MapActorScalePlusPct));
        ApplyMapChargeBlocks(map, Add);
        AddFxAreaStatsForPlayer(map, Add, LeagueFor(player));
        return stats ?? sources;
    }

    static string MapMovementKey(Player player) => $"Valdo/MovementOnHit/{CharacterName(player)}";

    static int RolledMapMovement(InstanceState instance, string key) =>
        instance.ContentState.TryGetValue(key, out string? saved)
        && int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out int percent) ? percent : 0;

    // This modifier rolls once per accepted hit, then belongs to the character in this map until the next hit.
    static bool RollMapMovementOnHit(Player player)
    {
        if (player.Instance is not { } instance || MapModsOf(player)?.Get(Stat.MapSupporterPlayersRandomMovementVelocityPlusPctFinalWhenHit)
            is not (> 0 and var range)) return false;
        var key = MapMovementKey(player);
        int rolled = (int)player.IncomingHitRandom.NextInt64(-range, (long)range + 1);
        if (rolled == RolledMapMovement(instance, key)) return false;
        instance.ContentState[key] = rolled.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>"Players cannot use Travel Skills" (map_player_travel_skills_disabled): the server refuses them.</summary>
    static string? TravelSkillsDisabledByMap(Player player, int effect) =>
        SkillsFor(player).IsTravel(effect) && MapModsOf(player)?.Get(Stat.MapPlayerTravelSkillsDisabled) > 0
            ? "travel skills are disabled in this area" : null;
}
