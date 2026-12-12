using System.Runtime.CompilerServices;

namespace GameServer.Modules.Heist;

/// <summary>A signed wing's player penalties advance in quarters of the common
/// alert bar. Never put these on the shared MapMods: two players can be in
/// different wings, or one can be safe in the entrance.</summary>
static class HeistAlertModifiers
{
    sealed record Effects(InstanceState Instance, int Quarters, int Fire, int Cold, int Lightning, int Maximum,
        int Armour, int Evasion, int Life, int Mana, int Shield, int Charges)
    {
        public bool Active => (Fire | Cold | Lightning | Maximum | Armour | Evasion | Life | Mana | Shield | Charges) != 0;
    }

    static readonly ConditionalWeakTable<Player, Effects> Current = new();

    public static void Register(string id)
    {
        GameEvents.PoolBonuses.Add(id, Defences);
        GameEvents.PlayerStatSources.Add(id, Recovery);
    }

    public static bool Loaded(Player p) => Current.TryGetValue(p, out var e) && e.Instance == p.Instance;

    public static async Task Apply(Player p, float alert)
    {
        int quarters = (int)(4 * alert);
        Current.TryGetValue(p, out var old);
        if (old?.Instance == p.Instance && old.Quarters == quarters) return;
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
            Get(Stat.HeistPlayerFlaskChargesGainedPlusPctPer25PctAlertLevel));
        Current.AddOrUpdate(p, next);
        if (!next.Active && old?.Active != true) return;
        RecomputePoolsAndSpeed(p);
        await WorldOf(p).RefreshStats();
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
        Scale(Stat.LifeRecoveryRatePlusPct, e.Life);
        Scale(Stat.ManaRecoveryRatePlusPct, e.Mana);
        Scale(Stat.EnergyShieldRecoveryRatePlusPct, e.Shield);
        if (e.Charges != 0) stats[Stat.FlaskChargesGainedPlusPct] = stats.GetValueOrDefault(Stat.FlaskChargesGainedPlusPct) + e.Charges;
        return stats;
    }
}
