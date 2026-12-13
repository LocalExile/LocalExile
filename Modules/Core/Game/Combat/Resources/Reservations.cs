using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static readonly IReadOnlyDictionary<string, string> ReservationNames = new Dictionary<string, string>
    {
        ["PurityOfElements"] = "purity_of_elements", ["PurityOfFire"] = "purity_of_fire",
        ["PurityOfIce"] = "purity_of_ice", ["PurityOfLightning"] = "purity_of_lightning",
        ["BloodAndSand"] = "blood_sand", ["FleshAndStone"] = "flesh_stone",
        ["ArcticArmour"] = "arctic_armour", ["TempestShield"] = "tempest_shield",
        ["HeraldOfAsh"] = "herald_of_ash", ["HeraldOfIce"] = "herald_of_ice",
        ["HeraldOfThunder"] = "herald_of_thunder", ["HeraldOfPurity"] = "herald_of_purity",
        ["HeraldOfAgony"] = "herald_of_agony", [HeraldHiveEffect] = "herald_of_the_breach", ["SummonSkitterbots"] = "skitterbots",
        ["PetrifiedBlood"] = "petrified_blood", ["TemporalChains"] = "temporal_chains",
        ["ElementalWeakness"] = "elemental_weakness", ["Enfeeble"] = "enfeeble",
        ["Flammability"] = "flammability", ["Frostbite"] = "frostbite", ["Conductivity"] = "conductivity",
        ["Vulnerability"] = "vulnerability", ["Despair"] = "despair", ["Punishment"] = "punishment",
    };

    static string ReservationStatName(string family) => ReservationNames.GetValueOrDefault(family, family.ToLowerInvariant());

    public static bool IsBlasphemySupport(string effect) => effect is "SupportBlasphemy"
        or "SupportAwakenedBlasphemy" or "SupportEldritchBlasphemy" or "SupportBlasphemyPlus";

    // The conversion supports carry remote_mined_by_support. Base reservation is independent of cost modifiers.
    static SkillCatalog.ReservationCost? ConvertedMineBaseReservation(SkillCatalog skills, SupportedGem gem)
    {
        if (gem.Stats.GetValueOrDefault(Stat.RemoteMinedBySupport) == 0) return null;
        var (mana, manaPercent, life, lifePercent) = skills.BaseResourceCosts(gem.Effect, gem.Level);
        return mana == 0 && manaPercent == 0 && life == 0 && lifePercent == 0
            ? null : new(mana, manaPercent * 100, life, lifePercent * 100);
    }

    // Whether the skill's reservation is taken from Life: its own gem, a support or player stat, or Blood Magic.
    static bool ReservesLifeInstead(Player player, SupportedGem gem, bool curse, Func<uint, int> get,
        SkillCatalog.ReservationCost? convertedMineReservation = null) =>
        SkillsFor(player).LifeReservation(gem.Effect, gem.Level) || convertedMineReservation is { IsLife: true }
        || get(Stat.KeystoneBloodMagic) != 0
        || get(Stat.BaseSkillReserveLifeInsteadOfMana) != 0 || get(Stat.SkillReserveLifeInsteadOfMana) != 0
        || curse && get(Stat.CurseAuraSkillsReserveLife) != 0
        || get(Stat.SkillsThatThrowMinesReserveLife) != 0 && PlacedKind(gem).Mine;

    static bool HasFixedManaReservation(string effect, Func<uint, int> get) =>
        IsHeraldAura(effect) && get(Stat.HeraldManaReservationOverride45Pct) != 0;

    public static (bool Life, int Efficiency) ReservationContext(Player player, ushort skill) =>
        ReservationContext(player, skill, null);

    public static (bool Life, int Efficiency) ReservationContext(Player player, ushort skill,
        IReadOnlyDictionary<uint, int>? playerStats)
    {
        var gem = SupportedSkill(player, skill);
        var skills = SkillsFor(player);
        if (skills.EffectId(gem.Effect) is ManaInfusedStaffEffect or SpellslingerEffect) return (false, 0);
        playerStats ??= StatSourceValues(player);
        int Own(uint n) => GolemStat(gem.Stats, n);
        int Get(uint n) => Own(n) + (n is var key
            ? playerStats.GetValueOrDefault(key) : 0);
        bool curse = gem.Supports.Any(s => IsBlasphemySupport(s.Effect.Id));
        bool life = ReservesLifeInstead(player, gem, curse, Get, ConvertedMineBaseReservation(skills, gem));
        string resource = life ? "life" : "mana";
        // Global efficiency is already in Pools. Add skill-local/support and family modifiers only.
        int efficiency = Own(Stat.BaseReservationEfficiencyPlusPct) + Own(Stat.ReservationEfficiencyPlusPct)
            + Own(Stat.Of($"base_{resource}_reservation_efficiency_+%")) + Own(Stat.Of($"{resource}_reservation_efficiency_+%"));
        string effect = AuraCatalog.Family(skills.EffectId(gem.Effect) ?? "");
        string name = ReservationStatName(effect);
        if (!life)
        {
            efficiency += Get(Stat.Of(name + "_mana_reservation_efficiency_+%"))
                - 2 * Get(Stat.Of(name + "_mana_reservation_efficiency_-2%_per_1"));
            if (effect == "Precision" && Get(Stat.PrecisionManaReservationEfficiencyPlus100Pct) != 0)
                efficiency += 100;
            if (effect.StartsWith("HeraldOf", StringComparison.Ordinal))
                efficiency += Get(Stat.HeraldSkillsManaReservationEfficiencyPlusPct)
                    - 2 * Get(Stat.HeraldSkillsManaReservationEfficiencyMinus2PctPer1);
            if (Own(Stat.SpellslingerTriggerOnWandAttackPct) > 0)
                efficiency += Get(Stat.SpellslingerManaReservationEfficiencyPlusPct)
                    - 2 * Get(Stat.SpellslingerManaReservationEfficiencyMinus2PctPer1);
            if (curse) efficiency += Get(Stat.CurseAuraSkillsManaReservationEfficiencyPlusPct)
                - 2 * Get(Stat.CurseAuraSkillsManaReservationEfficiencyMinus2PctPer1);
            int mineEfficiency = Get(Stat.ManaReservationEfficiencyPlusPctForSkillsThatThrowMines);
            if (mineEfficiency != 0 && PlacedKind(gem).Mine)
                efficiency = ActorScale.Saturate((long)efficiency + mineEfficiency);
        }
        if (!life && AuraCatalog.IsStance(effect)) efficiency += Get(Stat.StanceSkillsManaReservationEfficiencyPlusPct);
        efficiency += ExtraBannerReservationEfficiency(effect, Get, life);
        if (curse) efficiency += Get(Stat.CurseAuraSkillsReservationEfficiencyPlusPct);
        return (life, efficiency);
    }

    public static bool ReservationBudgetFits(Player player) => ReservationBudgetFits(player, player.Placed.All.Values);

    static bool ReservationBudgetFits(Player player, IEnumerable<PlacedSkills.Placed> placements) => ReservationBudgetFits(
        player, player.PetrifiedBlood.Active ? player.PetrifiedBlood.ManaPercent : 0,
        player.PetrifiedBlood.ReservesLife, player.PetrifiedBlood.ReservationEfficiencyPct, placements);

    public static bool ReservationBudgetFits(Player player, int percent, bool reservesLife, int efficiency) =>
        ReservationBudgetFits(player, percent, reservesLife, efficiency, player.Placed.All.Values);

    static bool ReservationBudgetFits(Player player, int percent, bool reservesLife, int efficiency,
        IEnumerable<PlacedSkills.Placed> placements)
    {
        int mana = reservesLife ? 0 : PetrifiedBlood.Required(player.Pools.Mana, player.Pools.ManaReservationEfficiencyPct, percent, efficiency);
        int proposedLife = reservesLife
            ? PetrifiedBlood.Required(player.Pools.Life, player.Pools.LifeReservationEfficiencyPct, percent, efficiency)
            : 0;
        var lifeReservation = LifeReservation.Of(player.Pools, player.QualifiedItemLifeReservationPercent,
            player.Auras.Values, proposedLife);
        return (long)AuraCatalog.RequiredMana(player.Pools, player.Auras.Values) + mana
                + PlacedSkills.Reserved(player.Pools, placements, false) + CooldownTriggerReservation(player, life: false)
                + CraftedAspectsReservedMana(player, player.Pools) <= player.Pools.Mana
            && (long)lifeReservation.Required + PlacedSkills.Reserved(player.Pools, placements, true)
                + CooldownTriggerReservation(player, life: true) + player.TemporarySkillLifeReserved
                + CraftedAspectsReservedLife(player)
                + ThirstForBloodReservedLife(player) + player.DissolutionLifeReserved < player.Pools.Life;
    }

    public static int AdditionalLifeReservation(Player player) => (int)Math.Clamp(
        (long)PetrifiedBlood.RequiredLife(player.Pools, player.PetrifiedBlood)
        + PlacedSkills.Reserved(player.Pools, player.Placed.All.Values, true)
        + CooldownTriggerReservation(player, life: true) + player.TemporarySkillLifeReserved
        + CraftedAspectsReservedLife(player)
        + ThirstForBloodReservedLife(player) + player.DissolutionLifeReserved,
        0, int.MaxValue);

    static int ReservedManaArmourIncrease(int reserved, int per50) =>
        ActorScale.Saturate((long)(reserved / 50) * per50);

    public static void ClampReservedResources(Player player)
    {
        int reserved = ReservedMana(player);
        bool radiantChanged = RadiantFaithReservationChanged(player);
        if (radiantChanged || player.StatSourcesCache?.Sources.GetValueOrDefault(Stat.ArmourPlusPer10UnreservedMaxMana) is not (null or 0)
            || player.Pools.ArmourPctPer50ReservedMana != 0
            && ReservedManaArmourIncrease(reserved, player.Pools.ArmourPctPer50ReservedMana) != player.Pools.ArmourPctFromReservedMana)
        {
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.AuraStatsDirty = true;
            if (radiantChanged)
            {
                player.EnergyShield.SetMaximum(player.Pools.EnergyShield);
                MarkPlayerStats(player, PlayerStatStep.Sources);
            }
        }
        uint manaBefore = player.PlayerMana, lifeBefore = player.PlayerLife;
        player.PlayerMana = Math.Min(player.PlayerMana, (uint)Math.Max(0, (long)player.Pools.Mana - reserved));
        player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, LifeReservationOf(player));
        if (player.PlayerMana != manaBefore) player.Frames.Area?.Life.ChangedMana(player, InstanceProtocol.LifeReasonClamp);
        if (player.PlayerLife != lifeBefore) player.Frames.Area?.Life.ChangedLife(player, InstanceProtocol.LifeReasonClamp);
        TrimLeechLocked(player);
    }

    /// <summary>Splits a player's mana reservation into wire flat points (+0x24) and percent basis points (+0x2a,
    /// 0..10000) so the client's <c>0x1401f2340</c> (<c>ceil(u2a * max / 10000) + flat</c>) equals total reserved.</summary>
    public static (uint Flat, ushort PercentBp) ReservedManaWire(Player player)
    {
        int total = Math.Max(0, ReservedMana(player));
        if (total == 0) return (0, 0);
        uint max = player.Pools.Mana;
        if (max == 0) return ((uint)total, 0);
        long pctBp = 0;
        int effBase = player.Pools.ManaReservationEfficiencyPct;
        foreach (var aura in player.Auras.Values)
        {
            if (aura.ReservesLife || aura.ManaPercent <= 0) continue;
            double eff = aura.FixedManaReservation ? 1 : Math.Max(-99L, (long)effBase + aura.ReservationEfficiencyPct) / 100.0 + 1;
            pctBp += (long)Math.Round(aura.ManaPercent / eff, MidpointRounding.AwayFromZero);
        }
        if (player.PetrifiedBlood.Active && !player.PetrifiedBlood.ReservesLife && player.PetrifiedBlood.ManaPercent > 0)
        {
            double eff = Math.Max(-99L, (long)effBase + player.PetrifiedBlood.ReservationEfficiencyPct) / 100.0 + 1;
            pctBp += (long)Math.Round(player.PetrifiedBlood.ManaPercent / eff, MidpointRounding.AwayFromZero);
        }
        return SplitReservationWire(total, max, pctBp);
    }

    /// <summary>Splits a player's life reservation into wire flat points (+0x24) and percent basis points (+0x2a,
    /// 0..10000) so the client's <c>0x1401f2340</c> matches <see cref="Player.PlayerReservedLife"/>.</summary>
    public static (uint Flat, ushort PercentBp) ReservedLifeWire(Player player)
    {
        int total = (int)Math.Min(int.MaxValue, player.PlayerReservedLife);
        if (total == 0) return (0, 0);
        uint max = player.Pools.Life;
        if (max == 0) return ((uint)total, 0);
        long pctBp = Math.Max(0L, player.QualifiedItemLifeReservationPercent) * 100L;
        int effBase = player.Pools.LifeReservationEfficiencyPct;
        foreach (var aura in player.Auras.Values)
        {
            bool explicitLife = aura.LifeFlat != 0 || aura.LifePercent != 0;
            if (!explicitLife && !aura.ReservesLife) continue;
            int percentCost = explicitLife ? aura.LifePercent : aura.ManaPercent;
            if (percentCost <= 0) continue;
            double eff = aura.FixedLifeReservation ? 1 : Math.Max(-99L, (long)effBase + aura.ReservationEfficiencyPct) / 100.0 + 1;
            pctBp += (long)Math.Round(percentCost / eff, MidpointRounding.AwayFromZero);
        }
        if (player.PetrifiedBlood.Active && player.PetrifiedBlood.ReservesLife && player.PetrifiedBlood.ManaPercent > 0)
        {
            double eff = Math.Max(-99L, (long)effBase + player.PetrifiedBlood.ReservationEfficiencyPct) / 100.0 + 1;
            pctBp += (long)Math.Round(player.PetrifiedBlood.ManaPercent / eff, MidpointRounding.AwayFromZero);
        }
        return SplitReservationWire(total, max, pctBp);
    }

    static (uint Flat, ushort PercentBp) SplitReservationWire(int totalReserved, uint maxPool, long rawPercentBp)
    {
        if (rawPercentBp <= 0 || maxPool == 0) return ((uint)Math.Max(0, totalReserved), 0);
        ushort bp = (ushort)Math.Clamp(rawPercentBp, 0L, 10000L);
        static int ClientPctReserved(uint max, ushort basisPoints) =>
            basisPoints == 0 ? 0 : (int)MathF.Ceiling((float)basisPoints * (float)max * 0.0001f);
        int pctPoints = ClientPctReserved(maxPool, bp);
        if (pctPoints > totalReserved)
        {
            bp = Math.Min(bp, InstanceProtocol.ReservedBasisPoints((uint)totalReserved, maxPool));
            while (bp > 0 && ClientPctReserved(maxPool, bp) > totalReserved) bp--;
            pctPoints = ClientPctReserved(maxPool, bp);
        }
        return ((uint)Math.Max(0, totalReserved - pctPoints), bp);
    }

    static readonly Func<Player, (uint Flat, ushort PercentBp)> ReservedManaWireHook = ReservedManaWire;
    static readonly Func<Player, (uint Flat, ushort PercentBp)> ReservedLifeWireHook = ReservedLifeWire;

    public static IDisposable InstallLifeReservationWire()
    {
        Volatile.Write(ref AreaLife.ReservedManaWire, ReservedManaWireHook);
        Volatile.Write(ref AreaLife.ReservedLifeWire, ReservedLifeWireHook);
        return new LifeReservationWireLease();
    }

    sealed class LifeReservationWireLease : IDisposable
    {
        public void Dispose()
        {
            Interlocked.CompareExchange(ref AreaLife.ReservedManaWire, null, ReservedManaWireHook);
            Interlocked.CompareExchange(ref AreaLife.ReservedLifeWire, null, ReservedLifeWireHook);
        }
    }
}
