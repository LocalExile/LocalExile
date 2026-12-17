/// <summary>
/// Dissolution of the Flesh (<c>unique_jewel_reserved_blood_maximum_life_+%_final</c> and
/// <c>reserve_life_instead_of_loss_from_damage_for_x_ms</c>):
/// <list type="bullet">
/// <item>Applies the final more-maximum-Life multiplier multiplicatively in pool calculation.</item>
/// <item>Redirects damage that would remove Life (after Ward, Energy Shield, Mana-before-Life and Petrified Blood)
/// into a temporary Life reservation pool instead of subtracting current Life directly, while ignoring non-damage
/// life costs and sacrifices.</item>
/// <item>Kills the player cleanly when <c>normalReserved + dissolutionReserved &gt;= maxLife</c>, clears the
/// damage-reserved pool after <c>X</c> ms (<see cref="Game.AreaTime"/>) without life damage, and resets on death,
/// town entry, jewel removal, or area exit.</item>
/// </list>
/// </summary>
public static class DissolutionOfTheFlesh
{
    public const uint MaxLifeMoreStat = Stat.UniqueJewelReservedBloodMaximumLifePlusPctFinal;
    public const uint ReserveLifeInsteadOfLossStat = Stat.ReserveLifeInsteadOfLossFromDamageForXMs;

    sealed class State
    {
        public long ReservedLife;
        public double LastLifeDamageAt = double.NegativeInfinity;
        public double ResetWindowSeconds;
    }

    static readonly RuleTable<Player, State> States = new();

    static readonly string[] CombineInputs = ["current_more", "blood_more"];

    /// <summary>Combines <c>unique_jewel_reserved_blood_maximum_life_+%_final</c> multiplicatively into final Life more%.</summary>
    public static decimal CombineLifeMorePct(decimal currentLifeMorePct, int reservedBloodLifeMorePct)
    {
        decimal code = reservedBloodLifeMorePct == 0 ? currentLifeMorePct
            : (100m + currentLifeMorePct) * Math.Max(0m, 100m + reservedBloodLifeMorePct) / 100m - 100m;
        return !Quantities.HasOverrides ? code
            : Math.Clamp(Quantities.Of("dissolution_combine_life_more_pct", code, CombineInputs, [currentLifeMorePct, reservedBloodLifeMorePct]), -100m, int.MaxValue);
    }

    public static bool IsActive(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(ReserveLifeInsteadOfLossStat) > 0;

    public static bool IsActive(Func<uint, int> get) =>
        get(ReserveLifeInsteadOfLossStat) > 0;

    /// <summary>Current Life reserved from damage by Dissolution of the Flesh for <paramref name="player"/>.</summary>
    public static int ReservedLife(Player player) =>
        States.TryGetValue(player, out var s) ? (int)Math.Clamp(s.ReservedLife, 0L, int.MaxValue) : 0;

    /// <summary>Clears any damage-reserved Life pool for all tracked players (module hot-reload cleanup).</summary>
    public static void ResetAll()
    {
        foreach (var (player, _) in States) Reset(player);
    }

    /// <summary>Clears any damage-reserved Life pool and notifies <see cref="AreaLife"/> if anything was active.</summary>
    public static bool Reset(Player player)
    {
        bool had = player.DissolutionLifeReserved > 0;
        if (States.TryGetValue(player, out var s))
        {
            had |= s.ReservedLife > 0;
            s.ReservedLife = 0;
            s.LastLifeDamageAt = double.NegativeInfinity;
            s.ResetWindowSeconds = 0;
        }
        if (player.DissolutionLifeReserved != 0)
            player.DissolutionLifeReserved = 0;
        if (had)
            RefreshAfterClear(player);
        return had;
    }

    /// <summary>Advances the <c>X</c>-ms no-damage-to-life window on <paramref name="now"/> (<see cref="Game.AreaTime"/>),
    /// clearing the damage-reserved pool once elapsed or when the jewel/area/town state is no longer active.</summary>
    public static bool Step(Player player, double now, IReadOnlyDictionary<uint, int> stats) =>
        Step(player, now, stats.GetValueOrDefault(ReserveLifeInsteadOfLossStat));

    public static bool Step(Player player, double now, Func<uint, int> get) =>
        Step(player, now, get(ReserveLifeInsteadOfLossStat));

    static bool Step(Player player, double now, int windowMs)
    {
        if (windowMs <= 0 || player.PlayerLife == 0 || Game.InTown(player))
            return Reset(player);
        if (!States.TryGetValue(player, out var s) || s.ReservedLife <= 0)
            return player.DissolutionLifeReserved > 0 && Reset(player);
        // Player.PlayerLife == 0 clears DissolutionLifeReserved on death; if revived without Reset(), sync here.
        if (player.DissolutionLifeReserved == 0)
        {
            s.ReservedLife = 0;
            s.LastLifeDamageAt = double.NegativeInfinity;
            s.ResetWindowSeconds = 0;
            return false;
        }
        double windowSeconds = windowMs / 1000.0;
        s.ResetWindowSeconds = windowSeconds;
        if (!double.IsFinite(s.LastLifeDamageAt) || now - s.LastLifeDamageAt < windowSeconds)
            return false;
        s.ReservedLife = 0;
        s.LastLifeDamageAt = double.NegativeInfinity;
        s.ResetWindowSeconds = 0;
        player.DissolutionLifeReserved = 0;
        RefreshAfterClear(player);
        return true;
    }

    /// <summary>Redirects <paramref name="lifeDamage"/> from damaging Life into Dissolution's reserved pool and returns
    /// the amount (if any) that <see cref="Player.PlayerLife"/> must be reduced by to stay within unreserved Life
    /// (0 when current Life is already below the new unreserved cap; full remaining Life when lethal).</summary>
    public static int ApplyLifeDamage(Player player, int lifeDamage, double now,
        IReadOnlyDictionary<uint, int> stats, bool leaveOneLife = false)
    {
        if (lifeDamage <= 0) return lifeDamage;
        int windowMs = stats.GetValueOrDefault(ReserveLifeInsteadOfLossStat);
        return windowMs <= 0 ? lifeDamage
            : ReserveDamage(player, lifeDamage, now, windowMs, stats.GetValueOrDefault(Stat.BaseCannotBeDamaged), leaveOneLife);
    }

    public static int ApplyLifeDamage(Player player, int lifeDamage, double now, Func<uint, int> get,
        bool leaveOneLife = false)
    {
        if (lifeDamage <= 0) return lifeDamage;
        int windowMs = get(ReserveLifeInsteadOfLossStat);
        return windowMs <= 0 ? lifeDamage
            : ReserveDamage(player, lifeDamage, now, windowMs, get(Stat.BaseCannotBeDamaged), leaveOneLife);
    }

    static int ReserveDamage(Player player, int lifeDamage, double now, int windowMs, int cannotBeDamaged, bool leaveOneLife)
    {
        if (player.PlayerLife == 0) return lifeDamage;
        if (player.Immune || cannotBeDamaged != 0)
            return 0;
        if (Game.InTown(player))
        {
            Reset(player);
            return 0;
        }
        Step(player, now, windowMs);
        var s = States.GetOrCreateValue(player);
        if (s.ReservedLife > 0 && player.DissolutionLifeReserved == 0)
            s.ReservedLife = 0;

        player.DissolutionLifeReserved = 0;
        int normalReserved = Game.LifeReservationFor(player, player.Auras.Values).Reserved;
        long maxLife = player.PlayerMaxLife;
        long newDissolution = Math.Min(maxLife, s.ReservedLife + lifeDamage);
        bool keepOneLife = leaveOneLife || Game.DeathProtected(player, now);
        if ((newDissolution < maxLife || keepOneLife) && normalReserved + newDissolution >= maxLife)
        {
            while (normalReserved + newDissolution >= maxLife)
            {
                AuraCatalog.Aura? cancellable = null;
                foreach (var aura in player.Auras.Values)
                {
                    if (!(aura.ReservesLife || aura.LifePercent > 0 || aura.LifeFlat > 0)
                        || Game.IsTemporaryAura(player, aura)) continue;
                    if (cancellable is null || aura.SkillId > cancellable.SkillId)
                        cancellable = aura;
                }
                if (player.PetrifiedBlood is { Active: true, ReservesLife: true } blood
                    && (cancellable is null || blood.SkillId > cancellable.SkillId))
                {
                    Game.CancelPetrifiedBloodReservation(player);
                    normalReserved = Game.LifeReservationFor(player, player.Auras.Values).Reserved;
                    continue;
                }
                if (cancellable is null || !player.Auras.Remove(cancellable.SkillId))
                    break;
                Game.EndReservationRuntimeLocked(player, cancellable);
                if (cancellable.BuffRow != 0)
                    player.Area?.Buffs.Clear(player.Id, cancellable.BuffRow, player.Id);
                player.AuraStatsDirty = true;
                normalReserved = Game.LifeReservationFor(player, player.Auras.Values).Reserved;
            }
        }
        if (keepOneLife && maxLife > normalReserved)
            newDissolution = Math.Min(newDissolution, maxLife - normalReserved - 1);
        long unreserved = Math.Max(0L, maxLife - normalReserved - newDissolution);

        s.ReservedLife = newDissolution;
        s.LastLifeDamageAt = now;
        s.ResetWindowSeconds = windowMs / 1000.0;
        player.DissolutionLifeReserved = (int)Math.Clamp(newDissolution, 0L, int.MaxValue);
        if (player.PlayerLifeCap != (int)unreserved)
            player.PlayerLifeCap = (int)unreserved;
        player.Frames.Area?.Life.ChangedLife(player);

        uint targetLife = (uint)Math.Min(player.PlayerLife, unreserved);
        return (int)Math.Max(0L, (long)player.PlayerLife - targetLife);
    }

    /// <summary>Applies Righteous Fire burn (<paramref name="lifeBurn"/>) to <paramref name="currentAfterRecovery"/>,
    /// reserving life down to at least 1 unreserved Life when Dissolution of the Flesh is active.</summary>
    public static uint ApplyBurn(Player player, uint currentAfterRecovery, int lifeBurn, double now, Func<uint, int> get)
    {
        if (lifeBurn <= 0) return currentAfterRecovery;
        if (!IsActive(get)) return (uint)Math.Max(1, (long)currentAfterRecovery - lifeBurn);
        ApplyLifeDamage(player, lifeBurn, now, get, leaveOneLife: true);
        return (uint)Math.Max(1, Math.Min(currentAfterRecovery, player.PlayerLifeCap));
    }

    static void RefreshAfterClear(Player player)
    {
        _ = Game.LifeReservationOf(player);
        player.Frames.Area?.Life.ChangedLife(player);
    }
}
