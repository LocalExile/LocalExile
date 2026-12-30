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
        public double ElementalRebuffStarted, ElementalRebuffUntil;
        public double ElementalRebuffSentAt = double.NegativeInfinity;
        public int ElementalRebuffStacks;
        public double PhysicalRebuffStarted, PhysicalRebuffUntil;
        public double PhysicalRebuffSentAt = double.NegativeInfinity;
        public int PhysicalRebuffStacks;
    }

    const int LunarisAspectMaxRebuffStacks = 8;

    sealed class CraftedAspectBundle
    {
        public readonly Dictionary<string, CraftedAspectSlot> Active = new(StringComparer.Ordinal);
        public bool RestoredFromSave;
        public bool Reconciling;
        public volatile int SolarisRadius;
        public volatile int ActiveCount;
    }

    sealed class SolarisExposureState
    {
        public GameArea? Area;
        public uint MonsterId;
        public ushort SkillId;
        public AreaTimer? ExpiryTimer;
        public readonly List<(double Until, int Effect)> Sunscald = [];
    }

    static readonly RuleTable<Player, CraftedAspectBundle> CraftedAspectBundles = new();
    // The aspects a character had on when its area connection closed: the intent survives the transition, the way the
    // auras' does (CharacterSaves.ActiveAuras), and is re-admitted in the next area. A new Player object starts every
    // area, so this is kept by character name.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<(string EffectId, CraftedAspectSlot Slot)>>
        RememberedAspects = new(StringComparer.OrdinalIgnoreCase);
    static readonly RuleTable<SpawnedMonster, SolarisExposureState> SolarisExposures = new();
    static volatile bool AnySolarisExposureActive;
    static volatile bool AnyLunarisAspectActive;

    static int BrineKingChillRadius(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return 0;
        lock (bundle)
            return bundle.Active.TryGetValue(AspectOfTheBrineKingEffect, out var slot) && slot.Active ? slot.Radius : 0;
    }

    /// <summary>Whether the specified crafted Aspect is currently toggled on for <paramref name="player"/>.</summary>
    public static bool CraftedAspectActive(Player player, string effectId)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return false;
        lock (bundle)
            return bundle.Active.TryGetValue(effectId, out var slot) && slot.Active;
    }

    static bool AnyCraftedAspectActive(Player player, string? excludingEffectId = null)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return false;
        lock (bundle)
            return AnyCraftedAspectActiveLocked(bundle, excludingEffectId);
    }

    static bool AnyCraftedAspectActiveLocked(CraftedAspectBundle bundle, string? excludingEffectId = null)
    {
        foreach (var (id, slot) in bundle.Active)
            if (slot.Active && (excludingEffectId is null || !string.Equals(id, excludingEffectId, StringComparison.Ordinal)))
                return true;
        return false;
    }

    static bool AnyAspectActive(Player player, string? excludingCraftedEffectId = null) =>
        player.Auras.Values.Any(a => AuraCatalog.IsAspect(a.EffectId))
        || AnyCraftedAspectActive(player, excludingCraftedEffectId);

    static void SuspendManaCraftedAspectsLocked(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return;
        lock (bundle)
        {
            foreach (var (effectId, slot) in bundle.Active)
                if (slot.Active && !slot.ReservesLife)
                    DeactivateCraftedAspectLocked(player, effectId, slot);
            SyncSolarisRadiusLocked(bundle);
        }
    }

    static void SyncSolarisRadiusLocked(CraftedAspectBundle bundle)
    {
        bundle.ActiveCount = bundle.Active.Count;
        bundle.SolarisRadius = bundle.Active.TryGetValue(AspectOfSolarisEffect, out var slot) && slot.Active
            ? Math.Max(10, slot.Radius) : 0;
    }

    static int SolarisExposureRadius(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.SolarisRadius == 0) return 0;
        lock (bundle)
            return bundle.Active.TryGetValue(AspectOfSolarisEffect, out var slot) && slot.Active
                && CraftedAspectSourceAvailable(player, AspectOfSolarisEffect, slot) ? Math.Max(10, slot.Radius) : 0;
    }

    static int SunscaldEffect(SpawnedMonster monster, double now)
    {
        if (!AnySolarisExposureActive || !SolarisExposures.TryGetValue(monster, out var state)) return 0;
        int effect = 0;
        lock (state)
            foreach (var stack in state.Sunscald)
                if (stack.Until > now) effect += stack.Effect;
        return effect;
    }

    static bool HasCraftedAspectReservations(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.ActiveCount == 0) return false;
        lock (bundle) return bundle.Active.Count > 0;
    }

    static int CraftedAspectReservationPercent(SkillCatalog.ReservationCost cost, bool reservesLife)
    {
        int percent = reservesLife ? cost.LifePercent : cost.ManaPercent;
        return percent > 0 ? percent : Math.Max(cost.LifePercent, cost.ManaPercent);
    }

    static bool RepriceCraftedAspectReservations(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.ActiveCount == 0) return false;
        bool changed = false;
        lock (bundle)
        {
            foreach (var (effectId, slot) in bundle.Active.ToArray())
            {
                // Suspended slots reserve nothing. Reconciliation restores them or removes a lost grant.
                if (!slot.Active) continue;
                if (!CraftedAspectSourceAvailable(player, effectId, slot)
                    || SupportedReservationCost(player, slot.SkillId) is not { } cost)
                {
                    DeactivateCraftedAspectLocked(player, effectId, slot);
                    bundle.Active.Remove(effectId);
                    changed = true;
                    continue;
                }
                if (effectId == AspectOfLunarisEffect)
                {
                    var gem = SupportedSkill(player, slot.SkillId);
                    slot.DurationSeconds = SkillDurationModifiers.Seconds(
                        gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 3000),
                        stats.GetValueOrDefault, gem.Stats.GetValueOrDefault, DurationKinds(player, slot.Effect));
                }
                var (life, efficiency) = ReservationContext(player, slot.SkillId, stats);
                int percent = CraftedAspectReservationPercent(cost, life);
                if (life == slot.ReservesLife && percent == slot.ReservationPercent && efficiency == slot.EfficiencyPct)
                    continue;
                (slot.ReservesLife, slot.ReservationPercent, slot.EfficiencyPct) = (life, percent, efficiency);
                if (!ReservationBudgetFits(player))
                {
                    DeactivateCraftedAspectLocked(player, effectId, slot);
                    bundle.Active.Remove(effectId);
                }
                changed = true;
            }
            if (changed) SyncSolarisRadiusLocked(bundle);
        }
        if (changed) player.AuraStatsDirty = true;
        return changed;
    }

    static int CraftedAspectsReservedMana(Player player, CharacterStats.Pools pools)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.ActiveCount == 0) return 0;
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
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.ActiveCount == 0) return 0;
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

    static bool IsCraftedAspectBuffRow(ushort row) =>
        row is BrineKingAspectBuffRow or SolarisAspectBuffRow or LunarisAspectBuffRow or ArakaaliAspectBuffRow;

    static ushort CraftedAspectBuffRow(string effectId) => effectId switch
    {
        AspectOfTheBrineKingEffect => BrineKingAspectBuffRow,
        AspectOfLunarisEffect => LunarisAspectBuffRow,
        AspectOfSolarisEffect => SolarisAspectBuffRow,
        _ => ArakaaliAspectBuffRow,
    };

    static void PopulateCraftedAspectSlot(Player player, string effectId, ushort skillId, int effect, uint hostId,
        SkillCatalog.ReservationCost reservation, SupportedGem gem, CraftedAspectSlot slot)
    {
        var context = ReservationContext(player, skillId);
        int reservationPct = context.Life ? reservation.LifePercent : reservation.ManaPercent;
        if (reservationPct <= 0) reservationPct = Math.Max(reservation.ManaPercent, reservation.LifePercent);
        slot.SkillId = skillId;
        slot.Effect = effect;
        slot.HostId = hostId;
        slot.ReservationPercent = reservationPct;
        slot.ReservesLife = context.Life;
        slot.EfficiencyPct = context.Efficiency;
        slot.Radius = gem.Stats.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius, 40);
        slot.DurationSeconds = effectId == AspectOfLunarisEffect
            ? SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 3000),
                CharacterPlayerStats(player).GetValueOrDefault, gem.Stats.GetValueOrDefault, DurationKinds(player, effect))
            : gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 3000) / 1000d;
        slot.IntervalSeconds = Math.Max(0.25, gem.Stats.GetValueOrDefault(Stat.SolarisAspectDebuffIntervalMs, 1000) / 1000d);
        slot.PrimaryValue = effectId switch
        {
            AspectOfTheBrineKingEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffChillEffectPlusPctToGrant, 50),
            AspectOfSolarisEffect => gem.Stats.GetValueOrDefault(Stat.SolarisAspectDebuffExposureEffectPlusPctToApply, 15),
            AspectOfArakaaliEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffWitherOnHitPctChanceToGrant, 100),
            AspectOfLunarisEffect => Math.Abs(gem.Stats.GetValueOrDefault(Stat.Of("lunaris_aspect_skill_physical_damage_taken_+%_final_per_phys_rebuff"), -2)),
            _ => 2,
        };
        slot.SecondaryValue = effectId switch
        {
            AspectOfTheBrineKingEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffColdPenetrationPctVsChilledEnemiesToGrant, 10),
            AspectOfArakaaliEffect => gem.Stats.GetValueOrDefault(Stat.ActiveSkillBuffLifeRecoveryRatePlusPctPerWitherOnSelfToGrant, 3),
            AspectOfLunarisEffect => Math.Abs(gem.Stats.GetValueOrDefault(Stat.Of("lunaris_aspect_skill_elemental_damage_taken_+%_final_per_ele_rebuff"), -2)),
            _ => 0,
        };
    }

    // The worn grant behind the aspect is still on the equipment: match by (HostId, EffectId), refresh SkillId, and
    // reprice reservation cost/efficiency/life-conversion so passive/gear changes take effect immediately.
    static bool CraftedAspectSourcePresent(Player player, string effectId, CraftedAspectSlot slot,
        bool refreshReservation, out bool reservationChanged)
    {
        reservationChanged = false;
        var match = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { } grant && grant.EffectId == effectId
            && (slot.HostId == 0 || grant.Host == slot.HostId)
            && !IsInactive(player, grant.Host));
        if (match is null || match.WornGrant is not { } matchedGrant) return false;
        slot.SkillId = match.Id;
        slot.Effect = match.Effect;
        slot.HostId = matchedGrant.Host;
        if (refreshReservation || slot.ReservationPercent <= 0)
        {
            var gem = SupportedSkill(player, match.Id);
            if (SkillsFor(player).Reservation(match.Effect, gem.Level) is not { } raw) return false;
            int prevPct = slot.ReservationPercent;
            bool prevLife = slot.ReservesLife;
            int prevEff = slot.EfficiencyPct;
            PopulateCraftedAspectSlot(player, effectId, match.Id, match.Effect, matchedGrant.Host, raw, gem, slot);
            reservationChanged = prevPct != slot.ReservationPercent || prevLife != slot.ReservesLife || prevEff != slot.EfficiencyPct;
        }
        return true;
    }

    // And the character can run it now: alive, outside a town and not between areas.
    static bool CraftedAspectSourceAvailable(Player player, string effectId, CraftedAspectSlot slot) =>
        !player.Closed && !player.LeavingArea && !player.RageRetired && player.PlayerLife > 0 && !InTown(player)
        && CraftedAspectSourcePresent(player, effectId, slot, refreshReservation: false, out _);

    // One slot's state: gone for good when its worn grant left the equipment, suspended while the character cannot run it
    // (dead, in a town, between areas) and running again when it can. False when the slot must be dropped.
    static bool ReconcileCraftedAspectLocked(Player player, CraftedAspectBundle bundle, string effectId,
        CraftedAspectSlot slot, bool refreshReservation = true)
    {
        if (!CraftedAspectSourcePresent(player, effectId, slot, refreshReservation, out bool reservationChanged))
        {
            DeactivateCraftedAspectLocked(player, effectId, slot);
            if (!player.Closed && !player.LeavingArea)
                CharacterSaves.SetCraftedAspectActive(CharacterName(player), effectId, false);
            return false;
        }
        if (!CraftedAspectSourceAvailable(player, effectId, slot))
        {
            // Dead, in a town or between areas: the running instance ends, the character's choice stays.
            if (slot.Active) DeactivateCraftedAspectLocked(player, effectId, slot);
            return true;
        }
        if (slot.Active)
        {
            if (reservationChanged)
            {
                ClampReservedResources(player);
                player.AuraStatsDirty = true;
                MarkPlayerStats(player, PlayerStatStep.Auras);
                player.Frames.Area?.Life.Changed(player);
            }
            return true;
        }
        if (EternalBlessingDisables(player, slot.SkillId)
            || player.Auras.Values.Any(a => AuraCatalog.IsAspect(a.EffectId))
            || AnyCraftedAspectActiveLocked(bundle, effectId)
            || !ReservationBudgetFits(player, slot.ReservationPercent, slot.ReservesLife, slot.EfficiencyPct))
            return true;
        slot.Active = true;
        if (effectId == AspectOfLunarisEffect) AnyLunarisAspectActive = true;
        slot.NextPulseAt = AreaTime(player);
        slot.ElementalRebuffUntil = 0;
        slot.ElementalRebuffSentAt = double.NegativeInfinity;
        slot.ElementalRebuffStacks = 0;
        slot.PhysicalRebuffUntil = 0;
        slot.PhysicalRebuffSentAt = double.NegativeInfinity;
        slot.PhysicalRebuffStacks = 0;
        ClampReservedResources(player);
        player.AuraStatsDirty = true;
        MarkPlayerStats(player, PlayerStatStep.Auras);
        player.Frames.Area?.Life.Changed(player);
        return true;
    }

    // Takes back what the last area connection (or character save on relog) remembered.
    static void RestoreRememberedCraftedAspectsLocked(Player player, CraftedAspectBundle bundle)
    {
        if (RememberedAspects.TryRemove(CharacterName(player), out var remembered))
        {
            bundle.RestoredFromSave = true;
            foreach (var (effectId, slot) in remembered)
                if (!bundle.Active.ContainsKey(effectId)) bundle.Active[effectId] = slot;
            bundle.ActiveCount = bundle.Active.Count;
            return;
        }
        if (bundle.RestoredFromSave) return;
        bundle.RestoredFromSave = true;
        foreach (string effectId in CharacterSaves.RememberedCraftedAspects(CharacterName(player)))
            if (IsCraftedAspectEffect(effectId) && !bundle.Active.ContainsKey(effectId))
                bundle.Active[effectId] = new CraftedAspectSlot();
        bundle.ActiveCount = bundle.Active.Count;
    }

    static void ReconcileCraftedAspectsLocked(Player player)
    {
        var bundle = CraftedAspectBundles.GetOrCreateValue(player);
        lock (bundle)
        {
            if (bundle.Reconciling) return;
            bundle.Reconciling = true;
            try
            {
                RestoreRememberedCraftedAspectsLocked(player, bundle);
                if (bundle.Active.Count == 0) return;
                foreach (var (effectId, slot) in bundle.Active.ToArray())
                    if (!ReconcileCraftedAspectLocked(player, bundle, effectId, slot, refreshReservation: true)) bundle.Active.Remove(effectId);
                SyncSolarisRadiusLocked(bundle);
            }
            finally { bundle.Reconciling = false; }
        }
    }

    static void PresentCraftedAspectsLocked(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle) || bundle.ActiveCount == 0) return;
        lock (bundle)
        {
            foreach (var (effectId, slot) in bundle.Active)
                if (slot.Active && CurrentGameWork)
                    player.Area.Buffs.Keep(player.Id, new(CraftedAspectBuffRow(effectId), player.Id, slot.SkillId));
        }
    }

    static bool CancelCraftedAspectLocked(Player player, Buff buff, out bool reservesLife)
    {
        reservesLife = false;
        if (!IsCraftedAspectBuffRow(buff.Row) || buff.Source != player.Id
            || !CraftedAspectBundles.TryGetValue(player, out var bundle)) return false;
        lock (bundle)
        {
            foreach (var (effectId, slot) in bundle.Active.ToArray())
            {
                if (!slot.Active || CraftedAspectBuffRow(effectId) != buff.Row) continue;
                reservesLife = slot.ReservesLife;
                DeactivateCraftedAspectLocked(player, effectId, slot);
                bundle.Active.Remove(effectId);
                SyncSolarisRadiusLocked(bundle);
                CharacterSaves.SetCraftedAspectActive(CharacterName(player), effectId, false);
                return true;
            }
        }
        return false;
    }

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
        ClampReservedResources(player);
        player.AuraStatsDirty = true;
        MarkPlayerStats(player, PlayerStatStep.Auras);
        player.Frames.Area?.Life.Changed(player);
    }

    internal static void ClearCraftedAspects(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return;
        CraftedAspectBundles.Remove(player);
        lock (bundle)
        {
            // The connection ends the running instances; what the character had on is remembered for the next area.
            if (bundle.Active.Count > 0)
                RememberedAspects[CharacterName(player)] = [.. bundle.Active.Select(kv => (kv.Key, kv.Value))];
            foreach (var (effectId, slot) in bundle.Active)
                DeactivateCraftedAspectLocked(player, effectId, slot);
            bundle.Active.Clear();
            bundle.ActiveCount = 0;
            bundle.SolarisRadius = 0;
        }
    }

    internal static void ForgetRememberedCraftedAspects(Player player) =>
        RememberedAspects.TryRemove(CharacterName(player), out _);

    internal static void ClearAllCraftedAspects()
    {
        foreach (var (player, _) in CraftedAspectBundles) ClearCraftedAspects(player);
        RememberedAspects.Clear();
        foreach (var (monster, state) in SolarisExposures)
        {
            GameArea? area;
            uint monsterId;
            lock (state)
            {
                state.ExpiryTimer?.Cancel();
                state.ExpiryTimer = null;
                state.Sunscald.Clear();
                area = state.Area;
                monsterId = state.MonsterId;
            }
            if (area is not null && monsterId != 0)
                area.Buffs.Clear(monsterId, SolarisAspectExposureBuffRow, monsterId);
            SolarisExposures.Remove(monster);
        }
        AnySolarisExposureActive = false;
        AnyLunarisAspectActive = false;
    }

    static CraftedAspectSlot? BuildCraftedAspectSlot(Player player, ushort skillId, int effect, string effectId,
        SkillCatalog.ReservationCost reservation)
    {
        var gem = SupportedSkill(player, skillId);
        if (gem.WornGrant is not { } grant || grant.EffectId != effectId || IsInactive(player, grant.Host))
            return null;
        var context = ReservationContext(player, skillId);
        int reservationPct = context.Life ? reservation.LifePercent : reservation.ManaPercent;
        if (reservationPct <= 0) reservationPct = Math.Max(reservation.ManaPercent, reservation.LifePercent);
        if (!ReservationBudgetFits(player, reservationPct, context.Life, context.Efficiency))
            return null;

        var slot = new CraftedAspectSlot
        {
            Active = true,
            NextPulseAt = AreaTime(player),
        };
        PopulateCraftedAspectSlot(player, effectId, skillId, effect, grant.Host, reservation, gem, slot);
        return slot;
    }

    internal static WornGrantedSkills.Grant[] CaptureCraftedAspects(Player player)
    {
        if (!CraftedAspectBundles.TryGetValue(player, out var bundle)) return [];
        var sources = PlayerSkillSourcesLocked(player);
        lock (bundle)
            return [.. from source in sources
                where source.Active && source.WornGrant.HasValue
                let grant = source.WornGrant.GetValueOrDefault()
                where bundle.Active.TryGetValue(grant.EffectId, out var slot) && slot.Active
                    && slot.SkillId == source.Id && slot.HostId == grant.Host
                select grant];
    }

    internal static void RestoreCraftedAspects(Player player, WornGrantedSkills.Grant[] carried)
    {
        if (carried.Length == 0 || player.Closed || player.RageRetired || player.PlayerLife == 0 || InTown(player))
            return;
        var sources = PlayerSkillSourcesLocked(player);
        var bundle = CraftedAspectBundles.GetOrCreateValue(player);
        lock (bundle)
        {
            foreach (var grant in carried)
            {
                if (player.Auras.Values.Any(a => AuraCatalog.IsAspect(a.EffectId)) || AnyCraftedAspectActiveLocked(bundle))
                    break;
                if (bundle.Active.TryGetValue(grant.EffectId, out var existing) && existing.Active)
                    continue;
                var source = sources.FirstOrDefault(skill => skill.Active && skill.WornGrant == grant);
                if (source is null || EternalBlessingDisables(player, source.Id)
                    || CastingSpell(player, grant.Effect) && SpellsDisabled(player)
                    || SkillsFor(player).Reservation(grant.Effect, grant.Level) is not { } reservation
                    || BuildCraftedAspectSlot(player, source.Id, grant.Effect, grant.EffectId, reservation) is not { } slot)
                    continue;
                bundle.Active[grant.EffectId] = slot;
                if (grant.EffectId == AspectOfLunarisEffect) AnyLunarisAspectActive = true;
                player.AuraStatsDirty = true;
                MarkPlayerStats(player, PlayerStatStep.Auras);
            }
            SyncSolarisRadiusLocked(bundle);
        }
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
                CharacterSaves.SetCraftedAspectActive(CharacterName(player), effectId, false);
                started = false;
            }
            else
            {
                if (player.Auras.Values.Any(a => AuraCatalog.IsAspect(a.EffectId))
                    || AnyCraftedAspectActiveLocked(bundle, effectId))
                    return false;
                var slot = BuildCraftedAspectSlot(player, skillId, effect, effectId, reservation);
                if (slot is null) return false;
                reservesLife = slot.ReservesLife;
                bundle.Active[effectId] = slot;
                if (effectId == AspectOfLunarisEffect) AnyLunarisAspectActive = true;
                CharacterSaves.SetCraftedAspectActive(CharacterName(player), effectId, true);
                ClampReservedResources(player);
                started = true;
            }
            SyncSolarisRadiusLocked(bundle);
        }

        player.AuraStatsDirty = true;
        MarkPlayerStats(player, PlayerStatStep.Auras);
        PresentStats(player);
        PresentNearby(player);
        await SendOwnAuraChanges(player);
        if (reservesLife)
        {
            int reservedLife = ReservedLife(player);
            var (flatLife, lifeBp) = ReservedLifeWire(player);
            await SendWorldRecord(player, player.Id,
                GameServer.Core.Protocol.Instance.InstanceProtocol.LifeUpdate(player.Id, player.PlayerLife, flatLife,
                    u2a: lifeBp, u2c: GameServer.Core.Protocol.Instance.InstanceProtocol.LifeReasonClamp),
                $"0x01b1 player life {player.PlayerLife}/{player.Pools.Life}, {reservedLife} reserved ({name} {(started ? "on" : "off")})");
        }
        await SendPlayerMana(player,
            $"0x01b1 player mana {player.PlayerMana}/{player.Pools.Mana}, {ReservedMana(player)} reserved ({name} {(started ? "on" : "off")})");
        await SendCraftedAspects(player);
        return true;
    }

    static void ApplyCraftedAspectStats(Player player, StatMap stats)
    {
        var bundle = CraftedAspectBundles.GetOrCreateValue(player);
        lock (bundle)
        {
            if (bundle.Reconciling) return;
            bundle.Reconciling = true;
            try
            {
                RestoreRememberedCraftedAspectsLocked(player, bundle);
                if (bundle.Active.Count == 0) return;
                foreach (var (effectId, slot) in bundle.Active.ToArray())
                {
                    if (!ReconcileCraftedAspectLocked(player, bundle, effectId, slot, refreshReservation: false))
                    {
                        bundle.Active.Remove(effectId);
                        bundle.ActiveCount = bundle.Active.Count;
                    }
                    if (!slot.Active) continue;
                    if (effectId == AspectOfTheBrineKingEffect)
                    {
                        stats[Stat.ChillEffectPlusPct] = ActorScale.Saturate(
                            (long)stats.GetValueOrDefault(Stat.ChillEffectPlusPct) + slot.PrimaryValue);
                        stats[Stat.ColdPenetrationPctVsChilledEnemies] = ActorScale.Saturate(
                            (long)stats.GetValueOrDefault(Stat.ColdPenetrationPctVsChilledEnemies) + slot.SecondaryValue);
                    }
                    else if (effectId == AspectOfArakaaliEffect)
                    {
                        stats[Stat.WitheredReflectedToSelf] = 1;
                        stats[Stat.WitheredOnHitFor2SecondsPctChance] = ActorScale.Saturate(
                            (long)stats.GetValueOrDefault(Stat.WitheredOnHitFor2SecondsPctChance) + slot.PrimaryValue);
                        stats[Stat.LifeRecoveryRatePlusPctPerWitherOnSelf] = ActorScale.Saturate(
                            (long)stats.GetValueOrDefault(Stat.LifeRecoveryRatePlusPctPerWitherOnSelf) + slot.SecondaryValue);
                    }
                }
                SyncSolarisRadiusLocked(bundle);
            }
            finally { bundle.Reconciling = false; }
        }
    }

    static DamageTakenWindow LunarisRebuffDamageWindow(Player player, DamageType type)
    {
        if (type == DamageType.Chaos || !CraftedAspectBundles.TryGetValue(player, out var bundle))
            return default;
        lock (bundle)
        {
            if (!bundle.Active.TryGetValue(AspectOfLunarisEffect, out var slot) || !slot.Active)
                return default;
            return type == DamageType.Physical
                ? new(slot.PhysicalRebuffStarted, slot.PhysicalRebuffUntil,
                    Math.Max(0, 1 - (slot.PrimaryValue > 0 ? slot.PrimaryValue : 2) * slot.PhysicalRebuffStacks / 100d))
                : new(slot.ElementalRebuffStarted, slot.ElementalRebuffUntil,
                    Math.Max(0, 1 - (slot.SecondaryValue > 0 ? slot.SecondaryValue : 2) * slot.ElementalRebuffStacks / 100d));
        }
    }

    static void GrantLunarisRebuffLocked(Player player, CraftedAspectSlot slot, bool physical, bool elemental, double now,
        bool fromDot)
    {
        double dur = slot.DurationSeconds;
        if (dur <= 0) return;
        if (physical)
        {
            if (now >= slot.PhysicalRebuffUntil) slot.PhysicalRebuffStacks = 0;
            int prev = slot.PhysicalRebuffStacks;
            if (prev == 0) slot.PhysicalRebuffStarted = now;
            slot.PhysicalRebuffStacks = Math.Min(LunarisAspectMaxRebuffStacks, prev + 1);
            slot.PhysicalRebuffUntil = now + dur;
            if (!fromDot || slot.PhysicalRebuffStacks != prev || now - slot.PhysicalRebuffSentAt >= 0.25)
            {
                slot.PhysicalRebuffSentAt = now;
                player.Area?.Buffs.Set(player.Id, new(LunarisPhysicalRebuffRow, player.Id, slot.SkillId,
                    Stacks: (ushort)slot.PhysicalRebuffStacks, U68: Buff.Seconds(dur)));
            }
        }
        if (elemental)
        {
            if (now >= slot.ElementalRebuffUntil) slot.ElementalRebuffStacks = 0;
            int prev = slot.ElementalRebuffStacks;
            if (prev == 0) slot.ElementalRebuffStarted = now;
            slot.ElementalRebuffStacks = Math.Min(LunarisAspectMaxRebuffStacks, prev + 1);
            slot.ElementalRebuffUntil = now + dur;
            if (!fromDot || slot.ElementalRebuffStacks != prev || now - slot.ElementalRebuffSentAt >= 0.25)
            {
                slot.ElementalRebuffSentAt = now;
                player.Area?.Buffs.Set(player.Id, new(LunarisElementalRebuffRow, player.Id, slot.SkillId,
                    Stacks: (ushort)slot.ElementalRebuffStacks, U68: Buff.Seconds(dur)));
            }
        }
    }

    static void RecordLunarisAspectDamageOverTime(Player player, DamageType type, double now)
    {
        if (!AnyLunarisAspectActive || type == DamageType.Chaos
            || !CraftedAspectBundles.TryGetValue(player, out var bundle))
            return;
        lock (bundle)
        {
            if (!bundle.Active.TryGetValue(AspectOfLunarisEffect, out var slot) || !slot.Active)
                return;
            GrantLunarisRebuffLocked(player, slot, physical: type == DamageType.Physical,
                elemental: DamageTypes.IsElemental(type), now, fromDot: true);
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

            GrantLunarisRebuffLocked(player, slot, physical: physical > 0, elemental: elemental > 0, now, fromDot: false);
            return (mitigatedPhys, mitigatedElem);
        }
    }

    static Task SendCraftedAspects(Player player) =>
        SendWorldRecords(player, player.Id, () => CraftedAspectsPresentationRecords(player));

    static byte[][]? CraftedAspectsPresentationRecords(Player player)
    {
        var bundle = CraftedAspectBundles.GetOrCreateValue(player);
        double now = AreaTime(player);
        var origin = player.Walk.Position(now);
        lock (bundle)
        {
            if (bundle.Reconciling) return null;
            bundle.Reconciling = true;
            try
            {
                RestoreRememberedCraftedAspectsLocked(player, bundle);
                if (bundle.Active.Count == 0) return null;
                foreach (var (effectId, slot) in bundle.Active.ToArray())
                {
                    if (!ReconcileCraftedAspectLocked(player, bundle, effectId, slot, refreshReservation: true))
                    {
                        bundle.Active.Remove(effectId);
                        bundle.ActiveCount = bundle.Active.Count;
                    }
                    if (!slot.Active || !CurrentGameWork) continue;
                    player.Area.Buffs.Keep(player.Id, new(CraftedAspectBuffRow(effectId), player.Id, slot.SkillId));
                    if (effectId == AspectOfSolarisEffect && !InGracePeriod(player) && now >= slot.NextPulseAt)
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
                            lock (exp)
                            {
                                exp.Area = player.Area;
                                exp.MonsterId = id;
                                exp.SkillId = slot.SkillId;
                                for (int i = exp.Sunscald.Count - 1; i >= 0; i--)
                                    if (exp.Sunscald[i].Until <= now) exp.Sunscald.RemoveAt(i);
                                if (exp.Sunscald.Count == 5) exp.Sunscald.RemoveAt(0);
                                exp.Sunscald.Add((now + expDuration, slot.PrimaryValue));
                            }
                            AnySolarisExposureActive = true;
                            SyncSunscaldBuffLocked(player.Area, player.Frames, id, monster, exp, now, player);
                        }
                    }
                }
                SyncSolarisRadiusLocked(bundle);
            }
            finally { bundle.Reconciling = false; }
        }
        return null;
    }

    static void SyncSunscaldBuffLocked(GameArea area, AreaFrames frames, uint monsterId, SpawnedMonster monster,
        SolarisExposureState state, double now, Player? caller = null)
    {
        double minUntil = double.PositiveInfinity, maxUntil = double.NegativeInfinity;
        int count;
        ushort skillId;
        lock (state)
        {
            state.ExpiryTimer?.Cancel();
            state.ExpiryTimer = null;
            for (int i = state.Sunscald.Count - 1; i >= 0; i--)
            {
                double until = state.Sunscald[i].Until;
                if (until <= now) { state.Sunscald.RemoveAt(i); continue; }
                if (until < minUntil) minUntil = until;
                if (until > maxUntil) maxUntil = until;
            }
            count = state.Sunscald.Count;
            skillId = state.SkillId;
        }
        if (count == 0 || monster.Dead || monster.Life == 0
            || !area.Monsters.TryGetValue(monsterId, out var live) || !ReferenceEquals(live, monster))
        {
            area.Buffs.Clear(monsterId, SolarisAspectExposureBuffRow, monsterId);
            return;
        }
        area.Buffs.Set(monsterId, new(SolarisAspectExposureBuffRow, monsterId, skillId,
            Stacks: (ushort)count, U68: Buff.Seconds(maxUntil - now), KeepInstance: true));
        long delayFrames = AreaDelayFrames(Math.Max(0, minUntil - now));
        void ScheduleOn(GameArea a)
        {
            if (!CurrentGameWork || !ReferenceEquals(a, area)) return;
            var timer = new AreaTimer
            {
                EndFrame = a.Frame + delayFrames,
                Source = CombatLifetime,
                OnEnd = _ =>
                {
                    if (!CurrentGameWork) return;
                    double at = !double.IsNaN(frames.Time) ? frames.Time : minUntil;
                    SyncSunscaldBuffLocked(a, frames, monsterId, monster, state, at);
                },
            };
            lock (state)
            {
                if (state.Sunscald.Count == 0) return;
                state.ExpiryTimer?.Cancel();
                state.ExpiryTimer = timer;
            }
            a.Timers.Add(timer, a.Frame);
        }
        if (caller is not null) InArea(caller, ScheduleOn);
        else ScheduleOn(area);
    }
}
