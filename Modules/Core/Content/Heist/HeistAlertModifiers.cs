using System.Runtime.CompilerServices;

namespace GameServer.Modules.Heist;

/// <summary>A signed wing's player penalties advance in quarters of the common
/// alert bar. Never put these on the shared MapMods: two players can be in
/// different wings, or one can be safe in the entrance.</summary>
static class HeistAlertModifiers
{
    sealed record Effects(InstanceState Instance, int Quarters, int Fire, int Cold, int Lightning, int Maximum,
        int Armour, int Evasion, int Life, int Mana, int Shield, int Charges,
        int Wing, bool Escaping, Dictionary<uint, int>? Gear)
    {
        public bool Active => Gear is { Count: > 0 } || (Fire | Cold | Lightning | Maximum | Armour | Evasion | Life | Mana | Shield | Charges) != 0;
    }

    static readonly ConditionalWeakTable<Player, Effects> Current = new();

    public static void Register(string id)
    {
        GameEvents.PoolBonuses.Add(id, Defences);
        GameEvents.PlayerStatSources.Add(id, Recovery);
    }

    public static bool Loaded(Player p) => Current.TryGetValue(p, out var e) && e.Instance == p.Instance;

    public static async Task Apply(Player p, HeistContractPlan? plan, HeistMissionController.MissionState? state,
        Dictionary<uint, int>? mapGear = null)
    {
        if (!Update(p, plan, state, mapGear)) return;
        RecomputePoolsAndSpeed(p);
        await WorldOf(p).RefreshStats();
    }

    static bool Update(Player p, HeistContractPlan? plan, HeistMissionController.MissionState? state, Dictionary<uint, int>? mapGear)
    {
        int quarters = (int)(4 * (state?.AlertLevel ?? 0));
        int wing = plan?.WingIndex ?? -1;
        bool escaping = state?.LockdownFinished ?? false;
        Current.TryGetValue(p, out var old);
        bool same = old is not null && old.Instance == p.Instance && old.Wing == wing && old.Escaping == escaping;
        if (same && old!.Quarters == quarters) return false;
        var gear = plan is null ? mapGear : same ? old!.Gear : HeistCrew.Combat(p, plan, escaping);
        var mods = MapRunOf(p)?.Mods;
        int Get(uint stat) => quarters == 0 ? 0 : quarters * (mods?.Get(stat) ?? 0);
        var next = new Effects(p.Instance, quarters,
            Get(Stat.HeistPlayerFireResistancePctPer25PctAlertLevel),
            Get(Stat.HeistPlayerColdResistancePctPer25PctAlertLevel),
            Get(Stat.HeistPlayerLightningResistancePctPer25PctAlertLevel),
            Get(Stat.HeistPlayerAdditionalMaximumResistancesPctPer25PctAlertLevel),
            Get(Stat.HeistPlayerArmourPlusPctFinalPer25PctAlertLevel),
            Get(Stat.HeistPlayerEvasionRatingPlusPctFinalPer25PctAlertLevel),
            Get(Stat.HeistPlayerLifeRecoveryRatePlusPctFinalPer25PctAlertLevel),
            Get(Stat.HeistPlayerManaRecoveryRatePlusPctFinalPer25PctAlertLevel),
            Get(Stat.HeistPlayerEnergyShieldRecoveryRatePlusPctFinalPer25PctAlertLevel),
            Get(Stat.HeistPlayerFlaskChargesGainedPlusPctPer25PctAlertLevel), wing, escaping, gear);
        Current.AddOrUpdate(p, next);
        return next.Active || old?.Active == true;
    }

    static CharacterStats.Bonus Defences(Player p, CharacterStats.Bonus bonus)
    {
        if (!Current.TryGetValue(p, out var e) || !e.Active || e.Instance != p.Instance) return bonus;
        return bonus with
        {
            FireResistance = bonus.FireResistance + e.Fire,
            ColdResistance = bonus.ColdResistance + e.Cold,
            LightningResistance = bonus.LightningResistance + e.Lightning,
            FireMaxResistance = bonus.FireMaxResistance + e.Maximum,
            ColdMaxResistance = bonus.ColdMaxResistance + e.Maximum,
            LightningMaxResistance = bonus.LightningMaxResistance + e.Maximum,
            ChaosMaxResistance = bonus.ChaosMaxResistance + e.Maximum,
            ArmourMorePct = (100m + bonus.ArmourMorePct) * Math.Max(0, 100 + e.Armour) / 100m - 100m,
            EvasionMorePct = (100m + bonus.EvasionMorePct) * Math.Max(0, 100 + e.Evasion) / 100m - 100m,
        };
    }

    static Dictionary<uint, int> Recovery(Player p, Dictionary<uint, int> stats)
    {
        if (!Current.TryGetValue(p, out var e) || !e.Active || e.Instance != p.Instance) return stats;
        void Scale(uint stat, int more)
        {
            if (more != 0)
                stats[stat] = (int)Math.Round((100L + stats.GetValueOrDefault(stat)) * Math.Max(0, 100 + more) / 100d) - 100;
        }
        if (e.Gear is { } gear)
            foreach (var (stat, amount) in gear) stats[stat] = stats.GetValueOrDefault(stat) + amount;
        Scale(Stat.LifeRecoveryRatePlusPct, e.Life);
        Scale(Stat.ManaRecoveryRatePlusPct, e.Mana);
        Scale(Stat.EnergyShieldRecoveryRatePlusPct, e.Shield);
        if (e.Charges != 0) stats[Stat.FlaskChargesGainedPlusPct] = stats.GetValueOrDefault(Stat.FlaskChargesGainedPlusPct) + e.Charges;
        return stats;
    }
}
