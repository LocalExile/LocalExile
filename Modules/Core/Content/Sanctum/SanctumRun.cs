using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// Per-character persistent Forbidden Sanctum run state (saved via <see cref="ISavedData"/>).
/// Models the complete 3.29 4-floor × 8-stage room graph, Resolve / Inspiration / Resolve Aegis,
/// Aureus coins, all 129 Boons / Afflictions / Pacts, Deferred Rewards, active Relics &amp; Unique Relic,
/// and No-Hit tracking for <c>The Original Scripture</c> → <c>Original Sin</c>.
/// </summary>
public sealed class SanctumRun
{
    public const int FloorCount = 4;
    public const int StagesPerFloor = 8; // Columns 0..6 regular rooms, column 7 = Floor Boss
    public const int BaseMaxResolve = 300;
    public const int HardCapResolve = 1000;
    public const int HardCapInspiration = 1000;
    public const double AegisRechargeSeconds = 4.0;
    public const string SaveKey = "sanctum_run_v1";
    /// <summary>v1 saves stored an already-banked room subtotal in <see cref="RoomAureus"/>; v2 tracks pending room Aureus separately.</summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>Serialized schema version; defaults to 1 so legacy JSON missing this field is migrated on load.</summary>
    public int SchemaVersion { get; set; } = 1;

    public bool Active { get; set; }
    public bool Completed { get; set; }
    public bool Failed { get; set; }
    public int AreaLevel { get; set; } = 83;
    public int Seed { get; set; }

    /// <summary>Current floor (0..3 = Archives/Vaults/Cathedral/Necropolis; 4 = Beyond / Lycia true form).</summary>
    public int CurrentFloor { get; set; }

    /// <summary>Current stage column on the current floor (0..7). -1 means standing in the foyer before room 0.</summary>
    public int CurrentStage { get; set; } = -1;

    /// <summary>Node index within the current stage column (0..2).</summary>
    public int CurrentRow { get; set; }

    /// <summary>True once the current room's encounter objective has been cleared and its reward room / exit is unlocked.</summary>
    public bool CurrentRoomCleared { get; set; }

    /// <summary>True once the current room's reward object (fountain / deal / deferral) has been used.</summary>
    public bool CurrentRewardClaimed { get; set; }

    // ---- Resolve / Inspiration / Resolve Aegis (3.29) ----
    public int Resolve { get; set; } = BaseMaxResolve;
    public int MaxResolve { get; set; } = BaseMaxResolve;
    public int Inspiration { get; set; }
    public int MaxAegis { get; set; }
    public int CurrentAegis { get; set; }
    public bool AegisBroken { get; set; }
    public double LastResolveLossAt { get; set; } = -100;

    /// <summary>Banked/spendable Aureus carried in this run (pending room drops stay in <see cref="RoomAureus"/>).</summary>
    public int Aureus { get; set; }

    /// <summary>Active persistent effect rows from <c>SanctumPersistentEffects</c> (Minor/Major Boons, Afflictions, Pacts).</summary>
    public List<int> ActiveEffectRows { get; set; } = [];

    /// <summary>Active Deferred Rewards (End of Floor and End of Sanctum).</summary>
    public List<DeferredOffer> DeferredEndOfFloor { get; set; } = [];
    public List<DeferredOffer> DeferredEndOfSanctum { get; set; } = [];

    /// <summary>Unique Relic name active on the altar for this run (e.g. "The Original Scripture"), if any.</summary>
    public string? ActiveUniqueRelic { get; set; }

    /// <summary>Aggregated modifier totals from regular Sanctum Relics placed on the altar when the run began.</summary>
    public RelicBonuses AltarBonuses { get; set; } = new();
    /// <summary>Lycia's room (floor 4's boss): its instance and the Beyond portal on her platform, where Beyond's exit
    /// portal brings the player back (0: not reached).</summary>
    public ulong LyciaRoomInstance { get; set; }
    public int LyciaPortalX { get; set; }
    public int LyciaPortalY { get; set; }

    /// <summary>All 4 floors' generated 8-stage room graphs.</summary>
    public List<FloorGraph> Floors { get; set; } = [];

    // ---- Ephemeral per-room choices (not critical to persist, regenerated if empty) ----
    public List<MerchantItem> CurrentMerchantStock { get; set; } = [];
    public List<PactChoice> CurrentPactChoices { get; set; } = [];
    public List<DeferredOffer> CurrentDeferralChoices { get; set; } = [];
    /// <summary>Per-pedestal Boss Room Treasure offers (flag = 1), persisted across reloads.</summary>
    public List<BossOfferPedestal> CurrentBossOffers { get; set; } = [];

    [JsonIgnore]
    public bool IsOriginalScriptureRun =>
        string.Equals(ActiveUniqueRelic, SanctumTables.OriginalScriptureName, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool HasMaxResolveIsOne => IsOriginalScriptureRun
        || SanctumRelics.UniqueRelicStat(ActiveUniqueRelic, Stat.SanctumMaximumResolveIs1) != 0;
    [JsonIgnore]
    public bool HasNoInspiration => IsOriginalScriptureRun
        || SanctumRelics.UniqueRelicStat(ActiveUniqueRelic, Stat.SanctumCannotHaveInspiration) != 0;
    [JsonIgnore]
    public bool HasNoResolveRecovery =>
        SanctumRelics.UniqueRelicStat(ActiveUniqueRelic, Stat.SanctumCannotRecoverHealth) != 0;
    [JsonIgnore]
    public bool HasPreventBoons =>
        SanctumRelics.UniqueRelicStat(ActiveUniqueRelic, Stat.SanctumPreventBoons) != 0;
    [JsonIgnore]
    public bool HasNoResolveDefences => IsOriginalScriptureRun
        || SanctumRelics.UniqueRelicStat(ActiveUniqueRelic, Stat.SanctumNoResolveDefences) != 0;
    [JsonIgnore]
    public bool HasHideRoomAll =>
        SanctumRelics.UniqueRelicStat(ActiveUniqueRelic, Stat.SanctumHideRoomAll) != 0;
    [JsonIgnore]
    public int UniqueRelicMinAreaLevel =>
        SanctumRelics.UniqueRelicStat(ActiveUniqueRelic, Stat.LocalUniqueRelicSanctumLevelRestriction);

    [JsonIgnore]
    public bool IsInBeyond => CurrentFloor >= FloorCount;

    public RoomNode? CurrentNode()
    {
        if (CurrentFloor < 0 || CurrentFloor >= Floors.Count) return null;
        if (CurrentStage < 0 || CurrentStage >= Floors[CurrentFloor].Stages.Count) return null;
        var col = Floors[CurrentFloor].Stages[CurrentStage];
        return CurrentRow >= 0 && CurrentRow < col.Count ? col[CurrentRow] : null;
    }

    public List<RoomNode> NextRoomChoices()
    {
        if (CurrentFloor < 0 || CurrentFloor >= Floors.Count) return [];
        var floor = Floors[CurrentFloor];
        if (CurrentStage < 0)
            return floor.Stages.Count > 0 ? floor.Stages[0] : [];
        if (CurrentStage + 1 >= floor.Stages.Count) return [];
        var cur = CurrentNode();
        var nextCol = floor.Stages[CurrentStage + 1];
        if (cur is null || cur.NextRowIndices.Count == 0) return nextCol;
        var list = new List<RoomNode>();
        foreach (int idx in cur.NextRowIndices)
            if (idx >= 0 && idx < nextCol.Count)
                list.Add(nextCol[idx]);
        return list.Count > 0 ? list : nextCol;
    }

    public bool HasEffect(string effectId) =>
        SanctumTables.EffectsById.TryGetValue(effectId, out var e) && ActiveEffectRows.Contains(e.Row);

    /// <summary>Most Boons a run may hold under Tight Choker (<c>AfflictionMaximumNumberOfBoons</c>: "a maximum of 5 Boons").</summary>
    public const int TightChokerBoons = 5;

    /// <summary>Whether a Boon can be gained now: Unassuming Brick, Tight Choker, and The Hour of Divinity.</summary>
    public bool CanGainBoon() =>
        !HasPreventBoons
        && !HasEffect("AfflictionPreventBoons")
        && (!HasEffect("AfflictionMaximumNumberOfBoons") || ActiveEffects().Count(e => e.IsBoon) < TightChokerBoons);

    /// <summary>Gains an effect. Gain rules: Unassuming Brick and Tight Choker refuse Boons; Glass Shard turns the next
    /// Boon into a random Minor Affliction (and goes); Accursed Prism adds a random Minor Affliction to each Affliction
    /// gained. What these rules add or remove besides <paramref name="effectRow"/> is queued in the Pending lists for the
    /// client; the caller sends <paramref name="effectRow"/> itself. False when <paramref name="effectRow"/> was not gained.</summary>
    public bool AddEffect(int effectRow)
    {
        if (!SanctumTables.EffectsByRow.TryGetValue(effectRow, out var info)) return false;
        if (ActiveEffectRows.Contains(effectRow)) return false;
        if (info.IsBoon)
        {
            if (!CanGainBoon()) return false;
            if (ConsumeEffect("AfflictionBoonConveretedToMinorAffliction"))
            {
                GainExtraMinorAffliction();
                return false;
            }
            // Silver Chalice: "The next Minor Boon you gain is converted into a random Major Boon".
            if (info.Category == SanctumTables.CategoryMinorBoon && ConsumeEffect("BoonNextMinorBoonConvertedToMajor"))
            {
                GainExtra(SanctumTables.MajorBoons);
                return false;
            }
        }
        if (info.IsAffliction)
        {
            // Crystal Chalice: "You cannot receive any more Minor Afflictions".
            if (info.Category == SanctumTables.CategoryMinorAffliction && HasEffect("BoonPreventMinorAfflictions")) return false;
            // Relics: "% chance to Avoid gaining an Affliction". An avoided one is not converted either.
            if (Relics.AvoidAfflictionChancePct > 0 && Random.Shared.Next(100) < Relics.AvoidAfflictionChancePct) return false;
            // Crystal Shard: "The next Affliction you gain is converted into a random Minor Boon".
            if (ConsumeEffect("BoonNextAfflictionConvertedToMinorBoon"))
            {
                GainExtra(SanctumTables.MinorBoons);
                return false;
            }
        }
        double relicsBefore = RelicEffect;
        ActiveEffectRows.Add(effectRow);
        AdjustRelicMaxResolve(relicsBefore);

        // On-gain effects (SanctumPersistentEffects descriptions): Tarnished Descry, Weakened Flesh, Inspiration boons.
        switch (info.Id)
        {
            case "BoonExtraMaximumResolve": AdjustMaxResolve(150); break;
            case "AfflictionReducedMaximumResolve": AdjustMaxResolve(-100); break;
            case "BoonExtraShield": SanctumCombat.GainInspiration(this, 100); break;
            // Mirror of Fortune / Sacred Mirror: duplicate one / up to three random Offer Rewards already taken.
            case "BoonDuplicateARandomDeferredReward": DuplicateOffers(1); break;
            case "BoonDuplicate3RandomDeferrals": DuplicateOffers(3); break;
        }
        if (info.IsAffliction)
            SanctumCombat.GainInspiration(this, Math.Max(0, Relics.InspirationOnAffliction) + (HasEffect("BoonShieldOnGainAffliction") ? 30 : 0));
        // Accursed Prism: not for its own gain, nor for the Affliction it adds.
        if (info.IsAffliction && info.Id != "AfflictionAfflictionOnGainAffliction" && !_prismGain
            && HasEffect("AfflictionAfflictionOnGainAffliction"))
        {
            _prismGain = true;
            try { GainExtraMinorAffliction(); }
            finally { _prismGain = false; }
        }
        return true;
    }

    [JsonIgnore] bool _prismGain;

    /// <summary>A random unowned Minor Affliction, gained and queued for the client (Glass Shard, Accursed Prism).</summary>
    void GainExtraMinorAffliction() => GainExtra(SanctumTables.MinorAfflictions);

    /// <summary>A random unowned effect of <paramref name="pool"/>, gained and queued for the client.</summary>
    void GainExtra(IReadOnlyList<SanctumTables.PersistentEffectInfo> pool)
    {
        var open = pool.Where(e => !ActiveEffectRows.Contains(e.Row)).ToArray();
        if (open.Length == 0) return;
        var pick = open[Random.Shared.Next(open.Length)];
        if (AddEffect(pick.Row)) PendingAddedEffects.Add(pick.Row);
    }

    /// <summary>Duplicates up to <paramref name="count"/> different random Offer Rewards held for the end of the floor or
    /// of the Sanctum.</summary>
    void DuplicateOffers(int count)
    {
        if (count <= 0) return;
        var held = DeferredEndOfFloor.Select(o => (List: DeferredEndOfFloor, Offer: o))
            .Concat(DeferredEndOfSanctum.Select(o => (List: DeferredEndOfSanctum, Offer: o)))
            .OrderBy(_ => Random.Shared.Next()).Take(count).ToList();
        foreach (var (list, offer) in held)
            list.Add(new DeferredOffer
            {
                Timing = offer.Timing, BaseItemId = offer.BaseItemId, DisplayName = offer.DisplayName,
                StackCount = offer.StackCount, DeferredRewardRow = offer.DeferredRewardRow,
            });
    }

    /// <summary>The Herald of the Scourge is defeated: the Unique Relic's "Duplicates up to # random Offer Rewards".</summary>
    public void OnHeraldDefeated() =>
        DuplicateOffers(SanctumRelics.UniqueRelicStat(ActiveUniqueRelic, Stat.MapLycia2DuplicateUpToXDeferredRewards));

    /// <summary>Steps a countdown effect (<c>{prefix}N</c> to <c>{prefix}N-1</c>, gone after 1) without the on-gain
    /// rules; false when none is held.</summary>
    public bool StepDown(string prefix, int max)
    {
        for (int n = 1; n <= max; n++)
        {
            if (!HasEffect(prefix + n)) continue;
            ConsumeEffect(prefix + n);
            if (n > 1 && SanctumTables.EffectsById.TryGetValue(prefix + (n - 1), out var next) && !ActiveEffectRows.Contains(next.Row))
            {
                ActiveEffectRows.Add(next.Row);
                PendingAddedEffects.Add(next.Row);
            }
            return true;
        }
        return false;
    }

    /// <summary>How much of the non-Unique Relics' effect is active: none under Orb of Negation, else 100% plus
    /// Enchanted Urn's 30% increased, less Unholy Urn's 50% reduced (sanctum_non_unique_relic_effect_+%).</summary>
    [JsonIgnore] public double RelicEffect =>
        HasEffect("AfflictionRelicsHaveNoEffect") ? 0
        : Math.Max(0, 1 + (HasEffect("BoonIncreasedRelicEffect") ? 0.3 : 0) - (HasEffect("AfflictionReducedEffectOfRelics") ? 0.5 : 0));

    /// <summary>The non-Unique Relics' bonuses as they apply now (<see cref="RelicEffect"/>).</summary>
    [JsonIgnore] public RelicBonuses Relics => RelicEffect == 1 ? AltarBonuses : new RelicBonuses
    {
        MaxResolve = Scale(AltarBonuses.MaxResolve),
        StartingMaxResolvePct = Scale(AltarBonuses.StartingMaxResolvePct),
        MaxResolveOnBossKill = Scale(AltarBonuses.MaxResolveOnBossKill),
        MaxResolveOnFountainUse = Scale(AltarBonuses.MaxResolveOnFountainUse),
        StartingInspiration = Scale(AltarBonuses.StartingInspiration),
        StartingAureus = Scale(AltarBonuses.StartingAureus),
        ResolveOnBossKill = Scale(AltarBonuses.ResolveOnBossKill),
        ResolveOnFountainUse = Scale(AltarBonuses.ResolveOnFountainUse),
        ResolveOnRoomCompletion = Scale(AltarBonuses.ResolveOnRoomCompletion),
        IncreasedResolveRecoveryPct = Scale(AltarBonuses.IncreasedResolveRecoveryPct),
        InspirationAtStartOfFloor = Scale(AltarBonuses.InspirationAtStartOfFloor),
        InspirationOnAffliction = Scale(AltarBonuses.InspirationOnAffliction),
        AvoidAfflictionChancePct = Scale(AltarBonuses.AvoidAfflictionChancePct),
        AureusOnRoomCompletion = Scale(AltarBonuses.AureusOnRoomCompletion),
        MonsterDoubleAureusChancePct = Scale(AltarBonuses.MonsterDoubleAureusChancePct),
        ChestDoubleAureusChancePct = Scale(AltarBonuses.ChestDoubleAureusChancePct),
        AdditionalRoomsRevealed = Scale(AltarBonuses.AdditionalRoomsRevealed),
        AdditionalMerchantChoices = Scale(AltarBonuses.AdditionalMerchantChoices),
        ReducedMerchantPricesPct = Scale(AltarBonuses.ReducedMerchantPricesPct),
        IncreasedRelicQuantityPct = Scale(AltarBonuses.IncreasedRelicQuantityPct),
        ProjectileResolveAvoidancePct = Scale(AltarBonuses.ProjectileResolveAvoidancePct),
        MeleeResolveAvoidancePct = Scale(AltarBonuses.MeleeResolveAvoidancePct),
        RecentlyHitResolveAvoidancePct = Scale(AltarBonuses.RecentlyHitResolveAvoidancePct),
        MitigationArmourPct = Scale(AltarBonuses.MitigationArmourPct),
        DoubleMitigationChancePct = Scale(AltarBonuses.DoubleMitigationChancePct),
        IncreasedResolveAegisPct = Scale(AltarBonuses.IncreasedResolveAegisPct),
        AegisRecoveryRatePct = Scale(AltarBonuses.AegisRecoveryRatePct),
        MonsterDamageTakenPct = Scale(AltarBonuses.MonsterDamageTakenPct),
        GuardDamageTakenPct = Scale(AltarBonuses.GuardDamageTakenPct),
        BossDamageTakenPct = Scale(AltarBonuses.BossDamageTakenPct),
        MonsterResolveDamagePct = Scale(AltarBonuses.MonsterResolveDamagePct),
        GuardResolveDamagePct = Scale(AltarBonuses.GuardResolveDamagePct),
        BossResolveDamagePct = Scale(AltarBonuses.BossResolveDamagePct),
        EquippedRelicCount = AltarBonuses.EquippedRelicCount,
    };

    int Scale(int value) => (int)Math.Truncate(value * RelicEffect);

    /// <summary>The Relics' Maximum Resolve follows <see cref="RelicEffect"/> when it changes.</summary>
    void AdjustRelicMaxResolve(double before)
    {
        int delta = AltarBonuses.StartingMaximum(RelicEffect) - AltarBonuses.StartingMaximum(before);
        if (delta != 0) AdjustMaxResolve(delta, raiseCurrent: false);
    }

    public bool RemoveEffect(int effectRow)
    {
        double relicsBefore = RelicEffect;
        if (!ActiveEffectRows.Remove(effectRow)) return false;
        AdjustRelicMaxResolve(relicsBefore);
        if (SanctumTables.EffectsByRow.TryGetValue(effectRow, out var info))
        {
            if (info.Id == "BoonExtraMaximumResolve") AdjustMaxResolve(-150);
            else if (info.Id == "AfflictionReducedMaximumResolve") AdjustMaxResolve(100, raiseCurrent: false);
        }
        return true;
    }

    /// <summary>Removes an effect by id and queues the client notification; returns false if it was not active.</summary>
    public bool ConsumeEffect(string effectId)
    {
        if (!SanctumTables.EffectsById.TryGetValue(effectId, out var e) || !RemoveEffect(e.Row)) return false;
        PendingRemovedEffects.Add(e.Row);
        return true;
    }

    /// <summary>Changes Maximum Resolve (The Original Scripture pins it at 1); gains raise current Resolve by the same amount.</summary>
    public void AdjustMaxResolve(int delta, bool raiseCurrent = true)
    {
        if (delta == 0 || HasMaxResolveIsOne) return;
        int before = MaxResolve;
        MaxResolve = Math.Clamp(MaxResolve + delta, 1, HardCapResolve);
        if (raiseCurrent && MaxResolve > before) Resolve += MaxResolve - before;
        Resolve = Math.Clamp(Resolve, 0, MaxResolve);
    }

    // ---- Per-room Boon/Affliction state ----
    /// <summary>Ivory Charm (<c>BoonBlockXHitsEachRoom</c>) already ignored a Hit in the current room.</summary>
    public bool IgnoredHitThisRoom { get; set; }
    /// <summary>Resolve or Inspiration was lost in the current room (<c>BoonGainShieldIfNoSanctumDamageTaken</c>).</summary>
    public bool LostResolveThisRoom { get; set; }
    /// <summary>The current room's Merchant shop was already rerolled (<c>BoonCanRerollMerchantShop</c>).</summary>
    public bool MerchantRerolled { get; set; }
    /// <summary>Pending Aureus collected in the current room (mode 1's second field); settled into <see cref="Aureus"/> once on room clear.</summary>
    public int RoomAureus { get; set; }
    /// <summary>Mark of Terror's Resolve Weakness ("Hits against you impact 50% more Resolve") lasts until this area time.</summary>
    [JsonIgnore] public double ResolveWeakUntil { get; set; } = double.NegativeInfinity;
    /// <summary>Chiselled Stone's Petrification lasts until this area time.</summary>
    [JsonIgnore] public double PetrifiedUntil { get; set; } = double.NegativeInfinity;
    /// <summary>Arcane Aegis's Arcane Buffer: no Resolve is lost until this area time.</summary>
    [JsonIgnore] public double ArcaneBufferUntil { get; set; } = double.NegativeInfinity;

    /// <summary>Effect rows added/removed by combat or room hooks, flushed to the client as mode 5/6 toasts.</summary>
    [JsonIgnore] public List<int> PendingAddedEffects { get; } = [];
    [JsonIgnore] public List<int> PendingRemovedEffects { get; } = [];

    public IReadOnlyList<SanctumTables.PersistentEffectInfo> ActiveEffects()
    {
        var list = new List<SanctumTables.PersistentEffectInfo>(ActiveEffectRows.Count);
        foreach (int row in ActiveEffectRows)
            if (SanctumTables.EffectsByRow.TryGetValue(row, out var info))
                list.Add(info);
        return list;
    }

    /// <summary>Creates a fresh 4-floor × 8-stage Sanctum run with all 3.29 room types, fountains, rewards, and altar bonuses.</summary>
    public static SanctumRun CreateNew(int areaLevel, RelicBonuses altarBonuses, string? uniqueRelicName, Random rng)
    {
        int clampedLevel = Math.Clamp(areaLevel, 68, 83);
        bool maxResolveOne = string.Equals(uniqueRelicName, SanctumTables.OriginalScriptureName, StringComparison.OrdinalIgnoreCase)
            || SanctumRelics.UniqueRelicStat(uniqueRelicName, Stat.SanctumMaximumResolveIs1) != 0;
        bool noInspiration = maxResolveOne
            || SanctumRelics.UniqueRelicStat(uniqueRelicName, Stat.SanctumCannotHaveInspiration) != 0;
        bool hideRooms = SanctumRelics.UniqueRelicStat(uniqueRelicName, Stat.SanctumHideRoomAll) != 0;

        int maxResolve = maxResolveOne
            ? 1
            : Math.Clamp(altarBonuses.StartingMaximum(1), 1, HardCapResolve);
        int startingInspiration = noInspiration
            ? 0
            : Math.Clamp(altarBonuses.StartingInspiration + altarBonuses.InspirationAtStartOfFloor, 0, HardCapInspiration);

        var run = new SanctumRun
        {
            SchemaVersion = CurrentSchemaVersion,
            Active = true,
            Completed = false,
            Failed = false,
            AreaLevel = clampedLevel,
            Seed = rng.Next(1, int.MaxValue),
            CurrentFloor = 0,
            CurrentStage = -1,
            CurrentRow = 0,
            CurrentRoomCleared = false,
            CurrentRewardClaimed = false,
            MaxResolve = maxResolve,
            Resolve = maxResolve,
            Inspiration = startingInspiration,
            Aureus = Math.Max(0, altarBonuses.StartingAureus),
            ActiveUniqueRelic = uniqueRelicName,
            AltarBonuses = altarBonuses,
            Floors = [],
        };

        for (int f = 0; f < FloorCount; f++)
            run.Floors.Add(GenerateFloor(f, clampedLevel, hideRooms ? -2 : altarBonuses.AdditionalRoomsRevealed, rng));

        return run;
    }

    static FloorGraph GenerateFloor(int floor, int areaLevel, int extraRevealed, Random rng)
    {
        var stages = new List<List<RoomNode>>(StagesPerFloor);

        // Stage counts per column: 1 -> 2 -> 3 -> 3 -> 3 -> 3 -> 2 -> 1 (Boss)
        int[] widths = [1, 2, 3, 3, 3, 3, 2, 1];
        int[] encounterPool =
        [
            SanctumTables.RoomExplore,
            SanctumTables.RoomArena,
            SanctumTables.RoomArena,
            SanctumTables.RoomLair,
            SanctumTables.RoomLair,
            SanctumTables.RoomGauntlet,
            SanctumTables.RoomMiniboss,
        ];

        for (int s = 0; s < StagesPerFloor; s++)
        {
            var col = new List<RoomNode>(widths[s]);
            for (int r = 0; r < widths[s]; r++)
            {
                bool isBoss = s == StagesPerFloor - 1;
                int encounterType = isBoss
                    ? SanctumTables.RoomBoss
                    : encounterPool[rng.Next(encounterPool.Length)];

                var encRooms = SanctumTables.EncounterRoomsFor(floor, encounterType);
                if (encRooms.Count == 0)
                    encRooms = SanctumTables.EncounterRoomsFor(floor, SanctumTables.RoomExplore);
                var encRoom = encRooms.Count > 0 ? encRooms[rng.Next(encRooms.Count)] : null;

                int rewardType = isBoss
                    ? SanctumTables.RewardFinal
                    : RollRewardRoomType(floor, s, rng);
                var rewardRoom = SanctumTables.RewardRoomFor(floor, rewardType);

                // Optional room affliction (about 30% of non-boss rooms carry a visible Minor Affliction).
                int? roomAffliction = null;
                if (!isBoss && s > 0 && rng.Next(100) < 30 && SanctumTables.MinorAfflictions.Count > 0)
                    roomAffliction = SanctumTables.MinorAfflictions[rng.Next(SanctumTables.MinorAfflictions.Count)].Row;

                string displayName = SanctumTables.RoomTypes.TryGetValue(encounterType, out var rt)
                    && rt.FloorNames.Length > floor
                    ? rt.FloorNames[floor]
                    : (encRoom?.Id ?? $"Floor {floor + 1} Room");

                int[] deferredCats = [-1, -1, -1];
                if (rewardType == SanctumTables.RewardDeferral)
                    deferredCats = RollDeferredCategoryPreview(floor, rng);

                col.Add(new RoomNode
                {
                    Floor = floor,
                    Stage = s,
                    Row = r,
                    EncounterType = encounterType,
                    EncounterRoomRow = encRoom?.Row ?? 0,
                    RewardType = rewardType,
                    RewardRoomRow = rewardRoom?.Row ?? 0,
                    DisplayName = displayName,
                    AfflictionRow = roomAffliction,
                    DeferredCategoryRows = deferredCats,
                    Revealed = s <= 1 + extraRevealed,
                });
            }
            stages.Add(col);
        }

        // Wire forward edges between adjacent columns so every room reaches at least one next room and every next room is reachable.
        for (int s = 0; s < StagesPerFloor - 1; s++)
        {
            var curCol = stages[s];
            var nextCol = stages[s + 1];
            var incoming = new HashSet<int>();

            for (int r = 0; r < curCol.Count; r++)
            {
                int primary = Math.Clamp((int)Math.Round(r * (double)(nextCol.Count - 1) / Math.Max(1, curCol.Count - 1)), 0, nextCol.Count - 1);
                curCol[r].NextRowIndices.Add(primary);
                incoming.Add(primary);

                if (nextCol.Count > 1)
                {
                    int alt = primary + (rng.Next(2) == 0 ? 1 : -1);
                    if (alt < 0) alt = 1;
                    if (alt >= nextCol.Count) alt = nextCol.Count - 2;
                    if (alt != primary && !curCol[r].NextRowIndices.Contains(alt))
                    {
                        curCol[r].NextRowIndices.Add(alt);
                        incoming.Add(alt);
                    }
                }
            }

            // Guarantee no orphaned node in nextCol.
            for (int nr = 0; nr < nextCol.Count; nr++)
            {
                if (!incoming.Contains(nr))
                {
                    int parent = Math.Clamp(nr, 0, curCol.Count - 1);
                    curCol[parent].NextRowIndices.Add(nr);
                }
            }

            foreach (var node in curCol)
                node.NextRowIndices.Sort();
        }

        return new FloorGraph { Floor = floor, Stages = stages, ChosenPath = new int[StagesPerFloor] };
    }

    static int[] RollDeferredCategoryPreview(int floor, Random rng)
    {
        int PickCat(int effectCat)
        {
            var pool = SanctumTables.DeferredRewards
                .Where(r => r.EffectCategory == effectCat && SanctumTables.OfferedOnFloor(r.RewardCategoryRow, floor))
                .ToArray();
            if (pool.Length == 0)
                pool = [.. SanctumTables.DeferredRewards.Where(r => SanctumTables.OfferedOnFloor(r.RewardCategoryRow, floor))];
            return pool.Length == 0 ? -1 : pool[rng.Next(pool.Length)].RewardCategoryRow;
        }
        // Retail Offers: right now (the lower SanctumSelectionDisplayOverride pool), at the end of the Floor, and on
        // completing the Sanctum.
        int PickNow()
        {
            var pool = SanctumTables.NowRewards.Where(n => SanctumTables.OfferedOnFloor(n.RewardCategoryRow, floor))
                .Select(n => n.RewardCategoryRow).Distinct().ToArray();
            return pool.Length == 0 ? -1 : pool[rng.Next(pool.Length)];
        }
        return
        [
            PickNow(),
            PickCat(SanctumTables.CategoryDeferredFloor),
            PickCat(SanctumTables.CategoryDeferredSanctum),
        ];
    }

    /// <summary>Rolls a 3.29 reward room type: all 4 fountain types, Merchant, Accursed Pact, Deferred Offer, Major/Minor Treasure.</summary>
    static int RollRewardRoomType(int floor, int stage, Random rng)
    {
        // Stage 0 has safe starter rewards; later stages roll full 3.29 distribution.
        int roll = rng.Next(100);
        if (stage == 0)
        {
            return roll switch
            {
                < 25 => SanctumTables.RewardFountain,
                < 50 => SanctumTables.RewardDeferral,
                < 70 => SanctumTables.RewardTreasureMinor,
                < 85 => SanctumTables.RewardBoonFountain,
                _ => SanctumTables.RewardMerchant,
            };
        }

        return roll switch
        {
            < 16 => SanctumTables.RewardFountain,        // Healing Fountain
            < 28 => SanctumTables.RewardCurseFountain,   // Afflicted Fountain
            < 38 => SanctumTables.RewardBoonFountain,    // Benevolent Fountain
            < 44 => SanctumTables.RewardRainbowFountain, // Radiant Fountain
            < 56 => SanctumTables.RewardMerchant,        // Divinia Merchant
            < 68 => SanctumTables.RewardDeal,            // Accursed Pact
            < 84 => SanctumTables.RewardDeferral,        // Deferred Currency Offer
            < 92 => SanctumTables.RewardTreasure,        // Major Treasure
            _ => SanctumTables.RewardTreasureMinor,      // Minor Treasure
        };
    }

    public string Serialize() => JsonSerializer.Serialize(this);

    public static SanctumRun? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var run = JsonSerializer.Deserialize<SanctumRun>(json);
            if (run is not null)
            {
                run.AltarBonuses ??= new();
                if (run.SchemaVersion < CurrentSchemaVersion)
                {
                    // Legacy v1 runs already added room drops into Aureus; clear RoomAureus so room clear does not double-credit them.
                    run.RoomAureus = 0;
                    run.SchemaVersion = CurrentSchemaVersion;
                }
            }
            return run;
        }
        catch { return null; }
    }

    public sealed class FloorGraph
    {
        public int Floor { get; set; }
        public List<List<RoomNode>> Stages { get; set; } = [];
        public int[] ChosenPath { get; set; } = new int[StagesPerFloor];
    }

    public sealed class RoomNode
    {
        public int Floor { get; set; }
        public int Stage { get; set; }
        public int Row { get; set; }
        public int EncounterType { get; set; }
        public int EncounterRoomRow { get; set; }
        public int RewardType { get; set; }
        public int RewardRoomRow { get; set; }
        public string DisplayName { get; set; } = "";
        public int? AfflictionRow { get; set; }
        public int[] DeferredCategoryRows { get; set; } = [-1, -1, -1];
        public bool Revealed { get; set; }
        public bool Visited { get; set; }
        public List<int> NextRowIndices { get; set; } = [];
    }

    public sealed class DeferredOffer
    {
        public string Timing { get; set; } = "Now"; // "Now", "Floor", "Sanctum"
        public string BaseItemId { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public int StackCount { get; set; } = 1;
        public int DeferredRewardRow { get; set; } = -1;
        /// <summary>A "right now" reward's SanctumSelectionDisplayOverride row, -1 for a deferred one.</summary>
        public int DisplayOverrideRow { get; set; } = -1;
        /// <summary>The Affliction an Offer choice costs (SanctumPersistentEffects row), -1 for none.</summary>
        public int AfflictionRow { get; set; } = -1;
    }

    public sealed class BossOfferPedestal
    {
        public List<DeferredOffer> Choices { get; set; } = [];
        public bool Claimed { get; set; }
    }

    public sealed class MerchantRelicMod
    {
        public ushort Hash { get; set; }
        public List<int> Values { get; set; } = [];
    }

    public sealed class MerchantItem
    {
        public string Kind { get; set; } = "Boon"; // "Boon", "Resolve", "Inspiration", "RemoveAffliction", "Relic"
        public int EffectRow { get; set; } = -1;
        public string Label { get; set; } = "";
        public int CostAureus { get; set; }
        /// <summary>List price before <see cref="PricePct"/> (wire mode 13 price); 0 for old saves falls back to CostAureus.</summary>
        public int BaseCost { get; set; }
        /// <summary>Merchant price adjustment percent (wire mode 13 +8), e.g. 50 for AfflictionMerchantCost.</summary>
        public int PricePct { get; set; }
        /// <summary>Resolve/Inspiration restored by a heal merchant choice (wire mode 13 +16/+20).</summary>
        public int HealAmount { get; set; }
        /// <summary>SanctumSelectionDisplayOverride row, -1 for none.</summary>
        public int DisplayOverride { get; set; } = -1;
        /// <summary>BaseItemTypes Id for a Merchant Relic offer (empty for non-relic choices).</summary>
        public string RelicBaseId { get; set; } = "";
        /// <summary>Rolled explicit mods shown as mode 13 Mod records and granted on purchase.</summary>
        public List<MerchantRelicMod> RelicMods { get; set; } = [];
        public bool Purchased { get; set; }
    }

    public sealed class PactChoice
    {
        public string Label { get; set; } = "";
        public string GainKind { get; set; } = "MajorBoon";
        public int GainValue { get; set; }
        public string CostKind { get; set; } = "ResolvePct";
        public int CostValue { get; set; }
        public bool Taken { get; set; }
    }

    public sealed class RelicBonuses
    {
        public int MaxResolve { get; set; }
        public int StartingMaxResolvePct { get; set; }
        public int MaxResolveOnBossKill { get; set; }
        public int MaxResolveOnFountainUse { get; set; }

        public int StartingMaximum(double effect)
        {
            int flat = (int)Math.Truncate(MaxResolve * effect);
            int percent = (int)Math.Truncate(StartingMaxResolvePct * effect);
            long total = Math.Max(0L, (long)BaseMaxResolve + flat) * Math.Max(0L, 100L + percent) / 100L;
            return (int)Math.Clamp(total, 1L, int.MaxValue);
        }
        public int StartingInspiration { get; set; }
        public int StartingAureus { get; set; }
        public int ResolveOnBossKill { get; set; }
        public int ResolveOnFountainUse { get; set; }
        public int ResolveOnRoomCompletion { get; set; }
        public int IncreasedResolveRecoveryPct { get; set; }
        public int InspirationAtStartOfFloor { get; set; }
        public int InspirationOnAffliction { get; set; }
        public int AvoidAfflictionChancePct { get; set; }
        public int AureusOnRoomCompletion { get; set; }
        public int MonsterDoubleAureusChancePct { get; set; }
        public int ChestDoubleAureusChancePct { get; set; }
        public int AdditionalRoomsRevealed { get; set; }
        public int AdditionalMerchantChoices { get; set; }
        public int ReducedMerchantPricesPct { get; set; }
        public int IncreasedRelicQuantityPct { get; set; }
        public int ProjectileResolveAvoidancePct { get; set; }
        public int MeleeResolveAvoidancePct { get; set; }
        public int RecentlyHitResolveAvoidancePct { get; set; }
        public int MitigationArmourPct { get; set; }
        public int DoubleMitigationChancePct { get; set; }
        public int IncreasedResolveAegisPct { get; set; }
        public int AegisRecoveryRatePct { get; set; }
        public int MonsterDamageTakenPct { get; set; }
        public int GuardDamageTakenPct { get; set; }
        public int BossDamageTakenPct { get; set; }
        public int MonsterResolveDamagePct { get; set; }
        public int GuardResolveDamagePct { get; set; }
        public int BossResolveDamagePct { get; set; }
        public int EquippedRelicCount { get; set; }
    }
}
