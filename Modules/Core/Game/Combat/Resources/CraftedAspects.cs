using GameServer.Core.World;

public static partial class Game
{
    public const string AspectOfTheBrineKingEffect = "AspectOfTheBrineKing";
    public const string AspectOfLunarisEffect = "AspectOfLunaris";
    public const string AspectOfSolarisEffect = "AspectOfSolaris";
    public const string AspectOfArakaaliEffect = "AspectOfArakaali";

    // BuffDefinitions rows verified in data/client.db:
    public const ushort BrineKingAspectBuffRow = 2793;
    public const ushort SolarisAspectBuffRow = 2794;
    public const ushort SolarisAspectExposureBuffRow = 2789;
    public const ushort LunarisAspectBuffRow = 2795;
    public const ushort LunarisElementalRebuffRow = 2787;
    public const ushort LunarisPhysicalRebuffRow = 2788;
    public const ushort ArakaaliAspectBuffRow = 2796;

    public static bool IsCraftedAspectEffect(string? effectId) => effectId is
        AspectOfTheBrineKingEffect or AspectOfLunarisEffect or AspectOfSolarisEffect or AspectOfArakaaliEffect;

    sealed class CraftedAspectSlot
    {
        public bool Active;
        public ushort SkillId;
        public int Effect;
        public uint HostId;
        public int ReservationPercent;
        public bool ReservesLife;
        public int EfficiencyPct;
        public int Radius;
        public double DurationSeconds;
        public double IntervalSeconds;
        public double NextPulseAt;
        public int PrimaryValue;
        public int SecondaryValue;
        public double ElementalRebuffUntil;
        public int ElementalRebuffStacks;
        public double PhysicalRebuffUntil;
        public int PhysicalRebuffStacks;
    }

    const int LunarisAspectMaxRebuffStacks = 8;

    sealed class CraftedAspectBundle
    {
        public readonly Dictionary<string, CraftedAspectSlot> Active = new(StringComparer.Ordinal);
    }

    sealed class SolarisExposureState
    {
        public GameArea? Area;
        public uint MonsterId;
        public double Until;
        public int ReductionPct;
        public uint SourceId;
    }

    static readonly RuleTable<Player, CraftedAspectBundle> CraftedAspectBundles = new();
    static readonly RuleTable<SpawnedMonster, SolarisExposureState> SolarisExposures = new();
    static volatile bool AnySolarisExposureActive;

    /// <summary>Whether the specified crafted Aspect is currently toggled on for <paramref name="player"/>.</summary>
    public static bool CraftedAspectActive(Player player, string effectId)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return false;
        lock (bundle)
            return bundle.Active.TryGetValue(effectId, out var slot) && slot.Active;
    }

    /// <summary>Fire resistance reduction (negative) from Aspect of Solaris Exposure on <paramref name="monster"/>.</summary>
    public static int SolarisAspectFireExposurePct(SpawnedMonster monster, double now) =>
        AnySolarisExposureActive && SolarisExposures.TryGetValue(monster, out var state)
        && !monster.Dead && monster.Life > 0 && now < state.Until
            ? -Math.Abs(state.ReductionPct)
            : 0;

    static int CraftedAspectsReservedMana(Player player, CharacterStats.Pools pools)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return 0;
        long total = 0;
        lock (bundle)
        {
            if (bundle.Active.Count == 0) return 0;
            foreach (var slot in bundle.Active.Values)
                if (slot.Active && !slot.ReservesLife)
                    total += PetrifiedBlood.Required(pools.Mana, pools.ManaReservationEfficiencyPct,
                        slot.ReservationPercent, slot.EfficiencyPct);
        }
        return (int)Math.Min(int.MaxValue, total);
    }

    static int CraftedAspectsReservedLife(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return 0;
        long total = 0;
        lock (bundle)
        {
            if (bundle.Active.Count == 0) return 0;
            foreach (var slot in bundle.Active.Values)
                if (slot.Active && slot.ReservesLife)
                    total += PetrifiedBlood.Required(player.Pools.Life, player.Pools.LifeReservationEfficiencyPct,
                        slot.ReservationPercent, slot.EfficiencyPct);
        }
        return (int)Math.Min(int.MaxValue, total);
    }

    static ushort CraftedAspectBuffRow(string effectId) => effectId switch
    {
        AspectOfTheBrineKingEffect => BrineKingAspectBuffRow,
        AspectOfLunarisEffect => LunarisAspectBuffRow,
        AspectOfSolarisEffect => SolarisAspectBuffRow,
        _ => ArakaaliAspectBuffRow,
    };

    static bool CraftedAspectSourceAvailable(Player player, string effectId, CraftedAspectSlot slot) =>
        !player.Closed && !player.LeavingArea && !player.RageRetired && player.PlayerLife > 0 && !InTown(player)
        && PlayerSkillSourcesLocked(player).Any(s => s.Active && s.Id == slot.SkillId
            && s.WornGrant is { } grant && grant.EffectId == effectId && grant.Host == slot.HostId
            && !IsInactive(player, grant.Host));

    static void DeactivateCraftedAspectLocked(Player player, string effectId, CraftedAspectSlot slot)
    {
        if (!slot.Active) return;
        slot.Active = false;
        if (player.Area is not null)
        {
            player.Area.Buffs.Clear(player.Id, CraftedAspectBuffRow(effectId), player.Id);
            if (effectId == AspectOfLunarisEffect)
            {
                player.Area.Buffs.Clear(player.Id, LunarisElementalRebuffRow, player.Id);
                player.Area.Buffs.Clear(player.Id, LunarisPhysicalRebuffRow, player.Id);
            }
        }
        player.AuraStatsDirty = true;
        MarkPlayerStats(player, PlayerStatStep.Auras);
    }

    internal static void ClearCraftedAspects(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return;
        CraftedAspectBundles.Remove(player);
        lock (bundle)
        {
            foreach (var (effectId, slot) in bundle.Active)
                DeactivateCraftedAspectLocked(player, effectId, slot);
            bundle.Active.Clear();
        }
    }

    internal static void ClearAllCraftedAspects()
    {
        foreach (var (player, _) in CraftedAspectBundles) ClearCraftedAspects(player);
        foreach (var (monster, state) in SolarisExposures)
        {
            if (state.Area is { } area && state.MonsterId != 0)
                area.Buffs.Clear(state.MonsterId, SolarisAspectExposureBuffRow, state.SourceId);
            SolarisExposures.Remove(monster);
        }
        AnySolarisExposureActive = false;
    }

    public static async Task<bool> ToggleCraftedAspect(Player player, ushort skillId, int effect, string name,
        SkillCatalog.ReservationCost reservation)
    {
        string? effectId = SkillsFor(player).EffectId(effect);
        if (effectId is null || !IsCraftedAspectEffect(effectId)
            || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)
            || EternalBlessingDisables(player, skillId) || CastingSpell(player, effect) && SpellsDisabled(player))
            return false;

        var bundle = CraftedAspectBundles.GetOrCreateValue(player);
        bool started;
        bool reservesLife;
        lock (bundle)
        {
            if (bundle.Active.TryGetValue(effectId, out var existing) && existing.Active)
            {
                reservesLife = existing.ReservesLife;
                DeactivateCraftedAspectLocked(player, effectId, existing);
                bundle.Active.Remove(effectId);
                started = false;
            }
            else
            {
                var gem = SupportedSkill(player, skillId);
                if (gem.WornGrant is not { } grant || grant.EffectId != effectId || IsInactive(player, grant.Host))
                    return false;
                var context = ReservationContext(player, skillId);
                reservesLife = context.Life;
                int reservationPct = context.Life ? reservation.LifePercent : reservation.ManaPercent;
                if (reservationPct <= 0) reservationPct = Math.Max(reservation.ManaPercent, reservation.LifePercent);
                if (!ReservationBudgetFits(player, reservationPct, context.Life, context.Efficiency))
                    return false;

                var slot = new CraftedAspectSlot
                {
                    Active = true,
                    SkillId = skillId,
                    Effect = effect,
                    HostId = grant.Host,
                    ReservationPercent = reservationPct,
                    ReservesLife = context.Life,
                    EfficiencyPct = context.Efficiency,
                    Radius = gem.Stats.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius, 40),
                    DurationSeconds = gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 3000) / 1000d,
                    IntervalSeconds = Math.Max(0.25, gem.Stats.GetValueOrDefault(Stat.SolarisAspectDebuffIntervalMs, 1000) / 1000d),
                    NextPulseAt = AreaTime(player),
                    PrimaryValue = effectId switch
                    {
                        AspectOfTheBrineKingEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffChillEffectPlusPctToGrant, 50),
                        AspectOfSolarisEffect => gem.Stats.GetValueOrDefault(Stat.SolarisAspectDebuffExposureEffectPlusPctToApply, 15),
                        AspectOfArakaaliEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffWitherOnHitPctChanceToGrant, 100),
                        AspectOfLunarisEffect => Math.Abs(gem.Stats.GetValueOrDefault(Stat.Of("lunaris_aspect_skill_physical_damage_taken_+%_final_per_phys_rebuff"), -2)),
                        _ => 2,
                    },
                    SecondaryValue = effectId switch
                    {
                        AspectOfTheBrineKingEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffColdPenetrationPctVsChilledEnemiesToGrant, 10),
                        AspectOfArakaaliEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffLifeRecoveryRatePlusPctPerWitherOnSelfToGrant, 3),
                        AspectOfLunarisEffect => Math.Abs(gem.Stats.GetValueOrDefault(Stat.Of("lunaris_aspect_skill_elemental_damage_taken_+%_final_per_ele_rebuff"), -2)),
                        _ => 0,
                    },
                };
                bundle.Active[effectId] = slot;
                ClampReservedResources(player);
                started = true;
            }
        }

        player.AuraStatsDirty = true;
        MarkPlayerStats(player, PlayerStatStep.Auras);
        PresentStats(player);
        PresentNearby(player);
        await SendOwnAuraChanges(player);
        if (reservesLife)
        {
            int reservedLife = ReservedLife(player);
            await SendWorldRecord(player, player.Id,
                GameServer.Core.Protocol.Instance.InstanceProtocol.LifeUpdate(player.Id, player.PlayerLife, (uint)reservedLife),
                $"0x01b1 player life {player.PlayerLife}/{player.Pools.Life}, {reservedLife} reserved ({name} {(started ? "on" : "off")})");
        }
        await SendPlayerMana(player,
            $"0x01b1 player mana {player.PlayerMana}/{player.Pools.Mana}, {ReservedMana(player)} reserved ({name} {(started ? "on" : "off")})");
        await SendCraftedAspects(player);
        return true;
    }

    static void ApplyCraftedAspectStats(Player player, StatMap stats)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return;
        lock (bundle)
        {
            if (bundle.Active.Count == 0) return;
            foreach (var (effectId, slot) in bundle.Active.ToArray())
            {
                if (!slot.Active || !CraftedAspectSourceAvailable(player, effectId, slot))
                {
                    DeactivateCraftedAspectLocked(player, effectId, slot);
                    bundle.Active.Remove(effectId);
                    continue;
                }
                if (effectId == AspectOfTheBrineKingEffect)
                {
                    stats[Stat.ChillEffectPlusPct] = ActorScale.Saturate(
                        (long)stats.GetValueOrDefault(Stat.ChillEffectPlusPct) + slot.PrimaryValue);
                    stats[Stat.ColdPenetrationPctVsChilledEnemies] = ActorScale.Saturate(
                        (long)stats.GetValueOrDefault(Stat.ColdPenetrationPctVsChilledEnemies) + slot.SecondaryValue);
                }
                else if (effectId == AspectOfArakaaliEffect)
                {
                    stats[Stat.WitheredOnHitFor2SecondsPctChance] = ActorScale.Saturate(
                        (long)stats.GetValueOrDefault(Stat.WitheredOnHitFor2SecondsPctChance) + slot.PrimaryValue);
                    stats[Stat.LifeRecoveryRatePlusPctPerWitherOnSelf] = ActorScale.Saturate(
                        (long)stats.GetValueOrDefault(Stat.LifeRecoveryRatePlusPctPerWitherOnSelf) + slot.SecondaryValue);
                }
            }
        }
    }

    // Aspect of Lunaris (3.29 client.db): taking Physical or Elemental damage grants Lunar Protection
    // (row 2788) or Lunar Resistance (row 2787), respectively, stacking up to 8 times (-2% less taken per stack, 3 s).
    static (int Physical, int Elemental) ApplyLunarisAspectMitigation(Player player, int physical, int elemental, double now)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle))
            return (physical, elemental);

        lock (bundle)
        {
            if (!bundle.Active.TryGetValue(AspectOfLunarisEffect, out var slot) || !slot.Active)
                return (physical, elemental);

            if (now >= slot.PhysicalRebuffUntil) slot.PhysicalRebuffStacks = 0;
            if (now >= slot.ElementalRebuffUntil) slot.ElementalRebuffStacks = 0;

            int physPerStack = slot.PrimaryValue > 0 ? slot.PrimaryValue : 2;
            int elemPerStack = slot.SecondaryValue > 0 ? slot.SecondaryValue : 2;
            double physFactor = Math.Max(0, 1 - physPerStack * slot.PhysicalRebuffStacks / 100.0);
            double elemFactor = Math.Max(0, 1 - elemPerStack * slot.ElementalRebuffStacks / 100.0);
            int mitigatedPhys = physical > 0 && slot.PhysicalRebuffStacks > 0
                ? (int)Math.Round(physical * physFactor) : physical;
            int mitigatedElem = elemental > 0 && slot.ElementalRebuffStacks > 0
                ? (int)Math.Round(elemental * elemFactor) : elemental;

            double dur = Math.Max(0.5, slot.DurationSeconds);
            if (physical > 0)
            {
                slot.PhysicalRebuffStacks = Math.Min(LunarisAspectMaxRebuffStacks, slot.PhysicalRebuffStacks + 1);
                slot.PhysicalRebuffUntil = now + dur;
                player.Area?.Buffs.Set(player.Id, new(LunarisPhysicalRebuffRow, player.Id, slot.SkillId,
                    Stacks: (ushort)slot.PhysicalRebuffStacks, U68: Buff.Seconds(dur)));
            }
            if (elemental > 0)
            {
                slot.ElementalRebuffStacks = Math.Min(LunarisAspectMaxRebuffStacks, slot.ElementalRebuffStacks + 1);
                slot.ElementalRebuffUntil = now + dur;
                player.Area?.Buffs.Set(player.Id, new(LunarisElementalRebuffRow, player.Id, slot.SkillId,
                    Stacks: (ushort)slot.ElementalRebuffStacks, U68: Buff.Seconds(dur)));
            }
            return (mitigatedPhys, mitigatedElem);
        }
    }

    static Task SendCraftedAspects(Player player) =>
        SendWorldRecords(player, player.Id, () => CraftedAspectsPresentationRecords(player));

    static byte[][]? CraftedAspectsPresentationRecords(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return null;
        double now = AreaTime(player);
        var origin = player.Walk.Position(now);
        lock (bundle)
        {
            if (bundle.Active.Count == 0) return null;
            foreach (var (effectId, slot) in bundle.Active.ToArray())
            {
                if (!CurrentGameWork || !slot.Active || !CraftedAspectSourceAvailable(player, effectId, slot))
                {
                    DeactivateCraftedAspectLocked(player, effectId, slot);
                    bundle.Active.Remove(effectId);
                    continue;
                }
                player.Area.Buffs.Keep(player.Id, new(CraftedAspectBuffRow(effectId), player.Id, slot.SkillId));
                if (effectId == AspectOfSolarisEffect && now >= slot.NextPulseAt)
                {
                    slot.NextPulseAt = now + slot.IntervalSeconds;
                    PresentIn(player, slot.IntervalSeconds);
                    int radius = Math.Max(10, slot.Radius);
                    double expDuration = Math.Max(1, slot.DurationSeconds);
                    foreach (var (id, monster) in player.Area.MonstersNear(origin, radius))
                    {
                        if (monster is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null }
                            || Dist(origin, monster.Walk.Position(now)) > radius)
                            continue;
                        var exp = SolarisExposures.GetOrCreateValue(monster);
                        exp.Area = player.Area;
                        exp.MonsterId = id;
                        exp.ReductionPct = Math.Max(exp.ReductionPct, slot.PrimaryValue);
                        exp.Until = Math.Max(exp.Until, now + expDuration);
                        exp.SourceId = player.Id;
                        AnySolarisExposureActive = true;
                        player.Area.Buffs.Set(id, new(SolarisAspectExposureBuffRow, player.Id, slot.SkillId,
                            U68: Buff.Seconds(expDuration), KeepInstance: true));
                    }
                }
            }
        }
        return null;
    }
}
