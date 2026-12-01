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
        public double PhysicalRebuffUntil;
    }

    sealed class CraftedAspectBundle
    {
        public readonly Dictionary<string, CraftedAspectSlot> Active = new(StringComparer.Ordinal);
    }

    sealed class SolarisExposureState
    {
        public double Until;
        public int ReductionPct;
        public uint SourceId;
    }

    static readonly RuleTable<Player, CraftedAspectBundle> CraftedAspectBundles = new();
    static readonly RuleTable<SpawnedMonster, SolarisExposureState> SolarisExposures = new();
    static volatile bool AnySolarisExposureActive;

    /// <summary>Whether the specified crafted Aspect is currently toggled on for <paramref name="player"/>.</summary>
    public static bool CraftedAspectActive(Player player, string effectId) =>
        CraftedAspectBundles.TryGetValue(player, out var bundle)
        && bundle.Active.TryGetValue(effectId, out var slot) && slot.Active;

    /// <summary>Fire resistance reduction (negative) from Aspect of Solaris Exposure on <paramref name="monster"/>.</summary>
    public static int SolarisAspectFireExposurePct(SpawnedMonster monster, double now) =>
        AnySolarisExposureActive && SolarisExposures.TryGetValue(monster, out var state)
        && !monster.Dead && monster.Life > 0 && now < state.Until
            ? -Math.Abs(state.ReductionPct)
            : 0;

    static int CraftedAspectsReservedMana(Player player, CharacterStats.Pools pools)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.Active.Count == 0) return 0;
        long total = 0;
        foreach (var slot in bundle.Active.Values)
            if (slot.Active && !slot.ReservesLife)
                total += PetrifiedBlood.Required(pools.Mana, pools.ManaReservationEfficiencyPct,
                    slot.ReservationPercent, slot.EfficiencyPct);
        return (int)Math.Min(int.MaxValue, total);
    }

    static int CraftedAspectsReservedLife(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.Active.Count == 0) return 0;
        long total = 0;
        foreach (var slot in bundle.Active.Values)
            if (slot.Active && slot.ReservesLife)
                total += PetrifiedBlood.Required(player.Pools.Life, player.Pools.LifeReservationEfficiencyPct,
                    slot.ReservationPercent, slot.EfficiencyPct);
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
                    _ => 10,
                },
                SecondaryValue = effectId switch
                {
                    AspectOfTheBrineKingEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffColdPenetrationPctVsChilledEnemiesToGrant, 10),
                    AspectOfArakaaliEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffLifeRecoveryRatePlusPctPerWitherOnSelfToGrant, 3),
                    _ => 0,
                },
            };
            bundle.Active[effectId] = slot;
            ClampReservedResources(player);
            started = true;
        }

        player.AuraStatsDirty = true;
        MarkPlayerStats(player, PlayerStatStep.Auras);
        PresentStats(player);
        PresentNearby(player);
        await SendOwnAuraChanges(player);
        if (reservesLife)
        {
            int reservedLife = ReservedLife(player);
            player.PlayerReservedLife = reservedLife;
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
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.Active.Count == 0) return;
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

    // Aspect of Lunaris: taking physical damage grants Elemental Rebuff (-10% elemental damage taken for 3 s);
    // taking elemental damage grants Physical Rebuff (-10% physical damage taken for 3 s).
    static (int Physical, int Elemental) ApplyLunarisAspectMitigation(Player player, int physical, int elemental, double now)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)
            || !bundle.Active.TryGetValue(AspectOfLunarisEffect, out var slot) || !slot.Active)
            return (physical, elemental);

        int mitigatedPhys = physical > 0 && now < slot.PhysicalRebuffUntil
            ? (int)Math.Round(physical * 0.9) : physical;
        int mitigatedElem = elemental > 0 && now < slot.ElementalRebuffUntil
            ? (int)Math.Round(elemental * 0.9) : elemental;

        double dur = Math.Max(0.5, slot.DurationSeconds);
        if (physical > 0)
        {
            slot.ElementalRebuffUntil = now + dur;
            player.Area?.Buffs.Set(player.Id, new(LunarisElementalRebuffRow, player.Id, slot.SkillId, U68: Buff.Seconds(dur)));
        }
        if (elemental > 0)
        {
            slot.PhysicalRebuffUntil = now + dur;
            player.Area?.Buffs.Set(player.Id, new(LunarisPhysicalRebuffRow, player.Id, slot.SkillId, U68: Buff.Seconds(dur)));
        }
        return (mitigatedPhys, mitigatedElem);
    }

    static Task SendCraftedAspects(Player player) =>
        SendWorldRecords(player, player.Id, () => CraftedAspectsPresentationRecords(player));

    static byte[][]? CraftedAspectsPresentationRecords(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.Active.Count == 0) return null;
        double now = AreaTime(player);
        var origin = player.Walk.Position(now);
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
                    exp.ReductionPct = Math.Max(exp.ReductionPct, slot.PrimaryValue);
                    exp.Until = Math.Max(exp.Until, now + expDuration);
                    exp.SourceId = player.Id;
                    AnySolarisExposureActive = true;
                    player.Area.Buffs.Set(id, new(SolarisAspectExposureBuffRow, player.Id, slot.SkillId,
                        U68: Buff.Seconds(expDuration), KeepInstance: true));
                }
            }
        }
        return null;
    }
}
