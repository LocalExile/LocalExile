using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using DamageModel = GameServer.Core.World.DamageModel;
using DamageType = GameServer.Core.World.DamageType;
using DamageTypes = GameServer.Core.World.DamageTypes;
using DamageTypeHistory = GameServer.Core.World.DamageTypeHistory;
using DamageOverTime = GameServer.Core.World.DamageOverTime;

public static partial class Game
{
    static readonly string[] FortifyExpiryInputs = ["per_stack", "stacks_lost"];

    static double ComputeFortifyExpireLifeRecovery(int perStack, int lost)
    {
        double code = (double)perStack * lost;
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("wave12_fortify_expire_life_recovery", code, FortifyExpiryInputs, [perStack, lost]));
    }

    /// <summary>Whether a stash tab goes out on area entry, so shop prices see the currency in it: a currency or grid tab
    /// (the only ones that hold shop currency) with currency (class StackableCurrency) in it.</summary>
    public static bool PreloadsForPrices(byte? tabType, IEnumerable<InventoryItem> inside, ItemCatalog catalog) =>
        StashRules.PreloadsForPrices(tabType, inside, catalog);

    // The characters in god mode, by name, for the Gateway's lifetime: every area is a new connection, so without this an
    // area change or a relog silently ended /god.
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> GodCharacters = new(StringComparer.OrdinalIgnoreCase);
    // The characters with /god on (Player.Immune), by name (as GodCharacters).
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> ImmuneCharacters = new(StringComparer.OrdinalIgnoreCase);

    // A new connection of a character in god mode is in it again (LoadProgress, before its pools are worked out). It only
    // switches on: a caller may have set it already.
    public static void RestoreGod(Player player)
    {
        if (GodCharacters.ContainsKey(CharacterName(player))) player.God = true;
        if (ImmuneCharacters.ContainsKey(CharacterName(player))) player.Immune = player.God;
    }

    // The mana the running auras reserve, and what is left for casting and regeneration.
    // Restoring an already enabled aura is not a fresh cast: transient mana availability must not discard its saved intent.
    public static IReadOnlyList<AuraCatalog.Aura> RestoreRememberedAuras(Player player, IEnumerable<string> saved)
    {
        if (player.Closed || player.LeavingArea || player.RageRetired || InTown(player)) return [];
        string[] savedList = [.. saved];
        var wanted = savedList.Select(AuraCatalog.Family).ToHashSet(StringComparer.Ordinal);
        var wantedStanceFamilies = savedList.Where(StanceCatalog.IsSource)
            .Select(StanceCatalog.SourceFamily).ToHashSet(StringComparer.Ordinal);
        var savedStance = CharacterSaves.Remembered(CharacterName(player)).Stance;
        string restoredStance = player.Auras.Values.Any(a => StanceCatalog.IsStance(a.EffectId))
            ? player.Stance : StanceCatalog.RestoredSelection(savedStance, savedList);
        wanted.ExceptWith(player.Auras.Values.Select(a => AuraCatalog.Family(a.EffectId)));
        if (wanted.Count == 0) return [];
        var candidates = new List<AuraCatalog.Aura>();
        var sourceFamilies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var gem in GemSkillEffects(player))
        {
            if (SkillsFor(player).EffectId(gem.Effect) is not { } effect) continue;
            bool stanceSource = StanceCatalog.IsSource(effect);
            string family = stanceSource ? StanceCatalog.SourceFamily(effect) : AuraCatalog.Family(effect);
            bool requested = stanceSource ? wantedStanceFamilies.Contains(family)
                : wanted.Contains(family) && AuraCatalog.Supported(effect);
            if (!requested) continue;
            if (AuraCatalog.IsAspect(effect) && AnyAspectActive(player)) continue;
            bool owned = stanceSource
                ? player.Auras.Values.Any(a => StanceCatalog.SourceFamily(a.EffectId) == family)
                : player.Auras.Values.Any(a => AuraCatalog.Family(a.EffectId) == family);
            if (owned || GemSkillInstanceDisabled(player, gem.Effect, gem.Id) is not null
                || OwnAuraSkillRestricted(player, gem.Effect, gem.Id)
                || SupportedReservationCost(player, gem.Id) is not { } reservation) continue;
            if (stanceSource && !sourceFamilies.Add(family)) continue;
            {
                string selected = StanceCatalog.IsSource(effect)
                    ? restoredStance : effect;
                var supported = SupportedSkill(player, gem.Id);
                var (supportEffect, affectsSelf) = AuraSupport(player, gem.Id);
                var context = ReservationContext(player, gem.Id);
                string? stance = StanceCatalog.IsSource(effect) || AuraCatalog.IsStance(effect) ? restoredStance : null;
                string effectId = StanceCatalog.IsSource(effect)
                    ? StanceCatalog.RuntimeEffectId(effect, restoredStance) : selected;
                bool hasSource = OwnAuraRestriction.IsAura(supported.Stats);
                var (artVariation, hideVisual, sourceVisual, buffVisual) =
                    ReservationCosmeticVisualsForGem(player, gem.Gem, effectId, hasSource);
                var candidate = new AuraCatalog.Aura(gem.Id, gem.Effect, effectId, gem.Name, player.NextBuff++,
                    AuraCatalog.BuffRow(effectId, stance),
                    reservation.ManaFlat, reservation.ManaPercent,
                    LifeFlat: reservation.LifeFlat, LifePercent: reservation.LifePercent,
                    Level: supported.Level, Quality: supported.Quality,
                    SourceBuff: hasSource ? player.NextBuff++ : null,
                    WornGrant: supported.WornGrant, SkillStats: [.. supported.Stats.Select(kv => (kv.Key, kv.Value))],
                    SupportEffectPct: supportEffect, AffectsSelf: affectsSelf, Stance: stance,
                    ReservesLife: context.Life, ReservationEfficiencyPct: context.Efficiency,
                    IsHerald: IsHeraldAura(effectId),
                    ArtVariation: artVariation, HideVisual: hideVisual, SourceVisual: sourceVisual, BuffVisual: buffVisual)
                    { FixedManaReservation = reservation.FixedMana, FixedLifeReservation = reservation.FixedLife };
                candidate = WithCasterAuraStamps(player, candidate, RawStatSourceValues(player));
                candidates.Add(stanceSource ? candidate with { StanceOwner = new object() } : candidate);
            }
        }
        var savedAdmissions = savedList.Select(id => StanceCatalog.IsSource(id)
            ? StanceCatalog.RuntimeEffectId(id, restoredStance) : id).ToArray();
        var admitted = AuraCatalog.Restore(savedAdmissions, candidates, player.Pools, InTown(player));
        var restored = new List<AuraCatalog.Aura>();
        bool heraldOfDoom = RawStatSourceValues(player).GetValueOrDefault(Stat.KeystoneHeraldOfDoom) != 0;
        foreach (var aura in admitted.OrderByDescending(EternalBlessingAura))
        {
            if (EternalBlessingDisables(player, aura.SkillId)
                || IsBlessingAura(aura) && player.Auras.Values.Any(IsBlessingAura)
                || AuraCatalog.IsAspect(aura.EffectId) && AnyAspectActive(player)
                || heraldOfDoom && aura.IsHerald && player.Auras.Values.Any(a => a.IsHerald)) continue;
            player.Auras[aura.SkillId] = aura;
            if (!ReservationBudgetFits(player))
            {
                player.Auras.Remove(aura.SkillId);
                EndReservationRuntimeLocked(player, aura);
            }
            else
            {
                StartGuardianBlessingLocked(player, aura, SupportedSkill(player, aura.SkillId));
                if (EternalBlessingAura(aura)) SuspendManaReservedAurasLocked(player);
                restored.Add(aura);
            }
        }
        if (restored.Count > 0)
        {
            if (restored.Any(a => StanceCatalog.IsStance(a.EffectId)))
                ReconcileStanceSelectionLocked(player, persist: false);
            player.AuraStatsDirty = true;
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
            // Restoration is a bulk admission: suspend over-capacity auras while retaining their intent.
            RepriceOwnAuras(player, out bool poolsRebuilt);
            if (poolsRebuilt)
            {
                player.ApplyMovementSpeed();
            }
            restored = [.. restored.Where(aura => player.Auras.ContainsKey(aura.SkillId))];
            if (restored.FirstOrDefault(a => a.EffectId == HeraldHiveEffect) is { } hive)
                EnsureHeraldHiveLocked(player, hive, AreaTime(player));
            player.PlayerMana = Math.Min(player.PlayerMana, (uint)UnreservedMana(player));
            player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, LifeReservationOf(player));
            Console.WriteLine($"[gateway] {CharacterName(player)}: restored saved auras: {string.Join(", ", restored.Select(a => a.EffectId))}");
        }
        return restored;
    }

    public static bool InGracePeriod(Player player)
    {
        double now = AreaTime(player);
        return player.EntryProtection.Protects(now, player.Walk.Position(now));
    }

    // The player object is in the new area: what starts on it there, the Grace Period and the passives' self buffs (each
    // area's connection starts without buffs, PassiveBuffAuras).
    public static async Task PlayerEnteredArea(Player player)
    {
        player.Connection.PlayerSent = true;
        await UpdateShownTransitions(player, "reconcile transitions after player entry");
        if (InTown(player)) ClearCountedCharges(player);
        ReconcileDeathAura(player);
        ReconcileFaminebind(player);
        if (player.Layout.Hash == StashCatalog.MenagerieHub)
        {
            bool visited;
            lock (player.Character.LeagueQuestFlags)
                visited = player.Character.LeagueQuestFlags.Contains(Quests.League.VisitedMenagerie);
            if (!visited)
                await SetLeagueQuestFlags(player, [Quests.League.VisitedMenagerie]);
        }
        await Send(player, [], "0x01c1 passive buffs (entering the area)", atGate: () => ForbiddenPassives.PassiveBuffPresentation(player));
    }

    public static async Task StartGracePeriod(Player player)
    {
        double now = AreaTime(player);
        bool hideout = HideoutCatalog.ByArea(player.Layout.Hash) is not null;
        if (player.EntryProtection.Start(now, player.Walk.Position(now), GracePeriod.BuffRow, InTown(player), hideout))
        {
            player.Area.Buffs.Set(player.Id, GracePeriod.Buff(player.Id));
            Note($"Grace Period: {GracePeriod.Seconds} seconds of entry protection");
        }
        await Task.CompletedTask;
    }

    // The resurrect Grace (the official's 20 s, after the teleport so the protection's origin is the new position).
    public static async Task StartResurrectGracePeriod(Player player)
    {
        double now = AreaTime(player);
        bool hideout = HideoutCatalog.ByArea(player.Layout.Hash) is not null;
        if (player.EntryProtection.StartResurrect(now, player.Walk.Position(now), GracePeriod.BuffRow, InTown(player), hideout))
        {
            player.Area.Buffs.Set(player.Id, GracePeriod.BeginResurrectPacket(player.Id));
            Note($"Grace Period: {GracePeriod.ResurrectSeconds} seconds of resurrect protection");
        }
        await Task.CompletedTask;
    }

    /// <summary>Commits all unsaved in-memory progress (XP, inventory, vitals, golems, and cached character/stash saves)
    /// to the permanent SQLite database when leaving an area or exiting.</summary>
    public static void FlushAreaProgress(Player player)
    {
        string name = CharacterName(player);
        CharacterSaves.SaveExperience(name);
        ItemsOf(player).SaveUnsaved();
        PersistVitals(player, bestEffort: true);
        SaveGolems(player);
        Saves.FlushSession(name, player.Character.Account, player.Character.League);
    }

    public static async Task EndGracePeriod(Player player, bool action = false)
    {
        double now = AreaTime(player);
        if (player.EntryProtection.End(now, player.Walk.Position(now), action) is ushort)
            player.Area.Buffs.Clear(player.Id, GracePeriod.BuffRow, player.Id);
        await Task.CompletedTask;
    }

    // WorldAreas IsTown, not the waypoint list: a town without a waypoint (Oriath, 2_11_town) is not a waypoint entry,
    // and reading the waypoint list made every such town a combat area.
    public static bool InTown(Player player) => WaypointCatalog.Areas.IsTown(player.Layout.Hash);

    // Non-town hubs and safe foyers that have IsTown=0, IsHideout=0, IsMapArea=0 in client.db WorldAreas
    // (The Sovereign, Kingsmarch, Azurite Mine Encampment, Rogue Harbour, Menagerie, Aspirants' Plaza, etc.).
    static readonly HashSet<string> NonCombatHubIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "DeepwaterHub", "Delve_Hub", "Delve_Endless", "HeistHub", "HeistHubEndless",
        "Menagerie_Hub", "KalguuranSettlersLeague", "Metamorphosis_Hub", "Synthesis_Hub",
        "BrequelHub", "ChayulaHub", "ChayulaLeague", "1_Labyrinth_AirlockClean", "Labyrinth_Airlock",
        "SanctumFoyer_Fellshrine", "SanctumFoyer_Fellshrine_Deal", "SanctumFoyer_Start",
        "2_11_atlas", "2_11_lab", "2_11_lab_trailer", "CharacterSelect",
    };

    // Each genuine campaign combat area and its act (WorldAreas Act).
    static Dictionary<string, int> CampaignCombatAreas = new(StringComparer.OrdinalIgnoreCase);
    static HashSet<string> VaalSideAreas = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Loads genuine Acts 1–10 campaign combat area IDs and Vaal side areas from <c>client.db</c> <c>WorldAreas</c> at startup.</summary>
    public static void LoadCampaignCombatAreas()
    {
        var areas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var vaal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("WorldAreas"))
        {
            foreach (var row in ClientTables.Table("WorldAreas"))
            {
                if (row.Text("Id") is not { Length: > 0 } id) continue;
                if (row.Bool("IsVaalArea"))
                {
                    vaal.Add(id);
                    continue;
                }
                int act = row.IntOrNull("Act") ?? 0;
                if (act is < 1 or > 10) continue;
                if (row.Bool("IsTown") || row.Bool("IsHideout") || row.Bool("IsMapArea")
                    || row.Bool("IsLabyrinthAirlock")
                    || row.Bool("IsLabyrinthArea") || row.Bool("IsLabyrinthBossArea"))
                    continue;
                // Standard campaign combat zones are named 1_<act>_... (Acts 1-5) or 2_<act>_... (Acts 6-10).
                if (id.Length >= 4 && (id[0] == '1' || id[0] == '2') && id[1] == '_' && char.IsAsciiDigit(id[2])
                    && id != TutorialObjects.Strand && !NonCombatHubIds.Contains(id))
                    areas.TryAdd(id, act);
            }
        }
        CampaignCombatAreas = areas;
        VaalSideAreas = vaal;
    }

    /// <summary>True for towns, hideouts, and non-town league hubs/foyers where combat encounters and chests never spawn.</summary>
    public static bool IsNonCombatHub(string areaId) =>
        !string.IsNullOrEmpty(areaId) && (NonCombatHubIds.Contains(areaId) || areaId.EndsWith("_town", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when <paramref name="player"/> is in a town, hideout, or non-town league hub/foyer.</summary>
    public static bool IsNonCombatHub(Player player) =>
        InTown(player) || HideoutCatalog.ByArea(player.Layout.Hash) is not null || IsNonCombatHub(player.Layout.Id);

    /// <summary>True only for genuine Acts 1–10 campaign combat areas (excluding towns, hideouts, hubs, Strand, maps, Vaal side areas, Labyrinth, and league encounters).</summary>
    public static bool IsCampaignCombatArea(string areaId) =>
        !string.IsNullOrEmpty(areaId) && CampaignCombatAreas.ContainsKey(areaId);

    /// <summary>Whether random league mechanics may roll or spawn in an area identified by <paramref name="areaHash"/>
    /// and <paramref name="areaId"/> (standard/Atlas maps with Atlas enabled, or genuine Acts 1–10 campaign combat zones).</summary>
    public static bool AllowsRandomLeagueEncounters(ushort areaHash, string? areaId, MapDevice.Run? map)
    {
        if (string.IsNullOrEmpty(areaId)) return false;
        if (HideoutCatalog.ByArea(areaHash) is not null || IsNonCombatHub(areaId)
            || areaId == TutorialObjects.Strand || LabyrinthTrials.InLabyrinth(areaId))
            return false;
        if (MapDevices.IsMapArea(areaHash))
            return map is not { Atlas: false } && MapDevices.IsRandomLeagueMapArea(areaHash);
        if (map is { Atlas: true })
            return !MapDevices.IsRecipeArea(map.Area.Hash16) && !MapDevices.IsUniqueMapArea(map.Area.Hash16);
        return IsCampaignCombatArea(areaId) || VaalSideAreas.Contains(areaId);
    }

    /// <summary>Whether random league mechanics may roll or spawn for <paramref name="player"/> (also checking
    /// area-instance exclusions such as sub-area fortress interiors).</summary>
    public static bool AllowsRandomLeagueEncounters(Player player, (int X, int Y)? at = null) =>
        player.Instance is not null && !IsNonCombatHub(player)
        && AllowsRandomLeagueEncounters(player.Layout.Hash, player.Layout.Id, MapRunOf(player))
        && !GameEvents.BlocksLeagueContentAt(player, at ?? (player.Layout.SpawnX, player.Layout.SpawnY));

    public static async Task EndAurasOnDeath(Player player)
    {
        if (player.PlayerLife != 0 || player.AuraDeathHandled || ProjectileOutputGuard.Value is { } before && !before()) return;
        await EndGracePeriod(player, action: true);
        List<AuraCatalog.Aura> ended;
        bool petrifiedEnded;
        if (player.PlayerLife != 0 || player.AuraDeathHandled || ProjectileOutputGuard.Value is { } current && !current()) return;
        player.AuraDeathHandled = true;
        // Reserved skills persist through death (current PoE): only the running instances end while dead. The saved
        // intent (auras, stance, Petrified Blood) stays, so ReconcileOwnAuras restores them once the player is alive.
        ended = [.. player.Auras.Values];
        petrifiedEnded = player.PetrifiedBlood.Active || player.Area.Buffs.Has(player.Id, PetrifiedBlood.BuffRow, player.Id);
        bool triggersEnded = ClearCooldownTriggersLocked(player);
        ClearInstantBuffSkillsLocked(player);
        player.Auras.Clear();
        foreach (var aura in ended) EndReservationRuntimeLocked(player, aura);
        ReconcileStanceSelectionLocked(player, persist: false);
        player.PetrifiedBlood.Clear();
        player.LeechDisplay.Clear();
        player.Lifetap.Clear();
        PresentLifeSpent(player, player.Id, 0);
        player.AuraStatsDirty = ended.Count > 0 || petrifiedEnded || triggersEnded || player.AuraStatsDirty;
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        await SendOwnAuraChanges(player);
        if (ended.Count > 0 || petrifiedEnded || triggersEnded)
        {
            await SendCharacterStats(player, PlayerStatChange.Auras);
            await SendPlayerMana(player, "aura reservation cleared on death");
        }
    }

    // Compiled mods call the two forms without a cause: their signatures stay.
    public static Task PlayerDied(Player player, string label, byte deathKind = InstanceProtocol.DeathKindNormal) =>
        PlayerDiedAtEpoch(player, label, deathKind: deathKind);

    public static Task PlayerDied(Player player, string label, DeathCause cause) =>
        PlayerDiedAtEpoch(player, label, null, cause);

    public static Task PlayerDiedAtEpoch(Player player,
        string label, int? expectedEpoch = null, byte deathKind = InstanceProtocol.DeathKindNormal) =>
        PlayerDiedAtEpoch(player, label, expectedEpoch, DeathCause.Unspecified, deathKind);

    public static Task PlayerDiedAtEpoch(Player player,
        string label, int? expectedEpoch, DeathCause cause, byte deathKind = InstanceProtocol.DeathKindNormal) =>
        PlayerDiedAtEpoch(player, label, expectedEpoch, cause, deathKind, null);

    internal static async Task PlayerDiedAtEpoch(Player player, string label, int? expectedEpoch,
        DeathCause cause, byte deathKind, GameArea? committedArea)
    {
        int deathEpoch;
        if (ProjectileOutputGuard.Value is { } guard && !guard()) return;
        // An admitted lethal hit can close the connection during its own write. Only the
        // caller holding that hit's area and epoch can complete it after a disconnect.
        if (committedArea is null ? player.Closed
            : expectedEpoch is null || !CurrentGameWork || !ReferenceEquals(player.Area, committedArea)) return;
        if (player.LeavingArea || player.PlayerLife != 0
            || expectedEpoch is int expected && expected != player.IncomingHitEpoch
            || player.DeathNotificationEpoch == player.IncomingHitEpoch) return;
        DetonateMonsterFusesOnPlayerDeath(player);
        RecordHardcoreDeath(player);
        player.InvalidateIncomingHits();
        ClearIncomingHitTriggers(player);
        player.DeathNotificationEpoch = deathEpoch = player.IncomingHitEpoch;
        RaiseDeathRuleEvent(player, "self");
        ClearTimedBuffsOnDeath(player);
        ClearUniqueCombatEffects(player);
        ClearCountedCharges(player);
        ProtectLinkedPlayersOnDeath(player);
        ResolveMercenaryPestilentPlayerDeath(player, AreaTime(player));
        RecoverAlliesOnPlayerDeath(player);
        if (player.PlayerUpdatesState is PlayerUpdatesState updates) updates.InsanityDue = 0;
        player.PlayerDeaths++;
        int nearbyFrenzyCharges = PlayerStat(player, Stat.GrantXFrenzyChargesToNearbyAlliesOnDeath);
        if (nearbyFrenzyCharges > 0)
        {
            double now = AreaTime(player);
            GrantNearbyChargesLocked(player, player.Walk.Position(now), now, NearbyChargeRadius,
                new(ChargeType.Frenzy, nearbyFrenzyCharges, "nearby ally death"), includeOwner: false);
        }
        FortificationOf(player).Clear();
        LeechOf(player).Clear(AreaTime(player));
        player.RecentEvents.Forget(StatConditions.SpentMana);
        ClearRageOnDeath(player);
        EndTimedUnholyMightLocked(player);
        ClearGhorrHunger(player);
        ClearPactConditionsOnDeath(player);
        using (ProjectileMutation(player, advance: false))
        {
            ClearRavenousLocked(player);
            RemovePlayerCursesLocked(player, allOwned: true);
            player.Area.Zones.Invalidate();
        }
        player.Area.Buffs.Clear(player.Id, LuckyArcBuffRow, player.Id);
        if (player.ProjectileRuntime is ProjectileSession projectiles)
        {
            ClearBeidatEmpowerment(projectiles);
            ClearGhorrEmpowerment(projectiles);
            ClearKtashEmpowerment(projectiles);
            projectiles.LyciaChannel = null;
            ClearLyciaEmpowerment(projectiles);
            RefreshLyciaPanel(projectiles);
        }
        player.Rampage.Clear();
        // Before RetireOwnedCombat drops the orb: its stage icon must be queued for removal with it, and the channel
        // that held it ends here rather than staying set for the respawned client to keep holding (the loop merely
        // returns on the zero life, so nothing else clears ChannelSkill).
        WinterOrbRetire(player);
        ClearCycloneStages(player);
        ClearReaveStages(player);
        SnipeRetire(player);
        RetireBladeFlurry(player, player.ChannelGeneration);
        MirageWarriorsRetire(player);
        player.RetireOwnedCombat();
        double deathAt = AreaTime(player);
        SetChannelSkill(player, 0, deathAt);
        player.ChannelGeneration++;
        lock (LevelUpdatesFor(player).Gate)
        {
            StartPaidChannelRecovery(player, player.PaidChannel, deathAt);
            ClearPaidChannel(player);
        }
        player.ChannelMovement = default;
        EndShieldChargeIfInterrupted(player);
        RetireNotableEffects(player);
        ChargesOnDeath(player);
        ClearOwnerAttacks(player);
        ClearBloodChargesOnDeath(player);
        ClearGluttonyOnDeath(player);
        ClearSteelBuffsOnDeath(player);
        ClearSmokeMineSpeed(player);
        ClearResonance(player);
        bool bladeEnded = false;
        if (CurrentEnergyBlade(player) is not null)
        using (ProjectileMutation(player, advance: false))
        {
            bladeEnded = ClearEnergyBlade(player);
            if (bladeEnded) EnergyBladeChanged(player);
        }
        EndTimedSkillBuffs(player);
        if (player.ProjectileRuntime is ProjectileSession { Active: true } sharpshooterSession)
            using (ProjectileMutation(player, advance: false))
                sharpshooterSession.EndSharpshootersOnDeath();
        player.WitchbaneImmunityUntil = 0;
        ClearMomentum(player);
        ClearDoubleStrikeMomentum(player);
        ClearTrauma(player);
        ClearWardBreakOnDeath(player);
        KeepChillingAreaLightning(player, 0);
        player.StrikeLocations.Clear();   // skill_location_memory is CancelOnDeath
        player.SpiritChieftains.End(AreaTime(player));   // the chieftain minion dies with the player
        player.Totems.KillAll(AreaTime(player));   // and his totems (the tick sends their deaths)
        SyncRejuvenationAllyZones(player, AreaTime(player), leaving: true);
        // Every "Recently" ends at death, the enemies' "hit by you" and "hit you" recently too.
        foreach (var monster in player.Area.Monsters.Values) monster.PlayerHitAt = monster.HitPlayerAt = double.NegativeInfinity;
        foreach (var (id, life) in RecoverBossesOnDeath(player))
            Note($"boss 0x{id:x} recovers to {life} life after player death");
        if (ProjectileOutputGuard.Value is { } current && !current()) return;
        PersistVitals(player, bestEffort: true);
        // Keep the caller's output-failure policy, but finish this death's cleanup, XP
        // and notifications before reporting the first broken write.
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? outputFailure = null;
        async Task Finish(Func<Task> step)
        {
            try { await step(); }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(player, ex))
            {
                outputFailure ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
        }
        await Finish(() => ResolveMercenaryAbyssalCryDeath(player));
        await Finish(() => SendVaalSouls(player));
        await Finish(() => SendRage(player));
        await Finish(() => ClearDeathDebuffs(player));
        await Finish(() => EndAurasOnDeath(player));
        int nominalPenalty = DeathExperiencePenaltyPercent(player);
        uint experience = player.Character.Experience;
        int deathLevel = GameServer.Core.World.Progression.LevelFor(experience, CharacterStats.LevelStarts);
        decimal xpPenalty = nominalPenalty > 0 && deathLevel >= 1 && deathLevel < CharacterStats.LevelStarts.Count
            && experience > CharacterStats.LevelStarts[deathLevel - 1]
            ? await GameEvents.ResolveDeathPenaltyPct(player, nominalPenalty) : 0;
        var (xpPenaltyPct, xpBefore, xpAfter) = ApplyDeathExperiencePenalty(player, xpPenalty);
        ClearLinkTargetDeathXpWaiver(player);
        if (xpAfter != xpBefore)
            await Finish(() => SendOwnWorldRecord(player, InstanceEntities.PlayerExperienceUpdate(player.Id, xpAfter),
                $"0x02bc death XP penalty -{xpPenaltyPct}% ({xpBefore} -> {xpAfter})"));
        if (xpPenaltyPct > 0)
            await Finish(() => Send(player, InstanceChat.ChatLine($"You have lost {xpPenaltyPct}% experience."),
                $"0x0017 death XP penalty chat ({xpPenaltyPct}%)"));
        int deaths = player.PlayerDeaths;
        await Finish(() => SendPlayerDeathPresentation(player, label, deathEpoch, deaths, deathKind));
        if (bladeEnded) await Finish(() => PublishEnergyBlade(player));
        ReleaseDeathTriggers(player);
        await Finish(() => GameEvents.RunPlayerDied(player, xpBefore - xpAfter));
        await Finish(() => GameEvents.RunPlayerDeath(
            new PlayerDiedContext(player, deathKind, deaths, player.Character.Hardcore, xpBefore - xpAfter)
                { Cause = cause }));
        outputFailure?.Throw();
    }

    public static Task SendPlayerDeathPresentation(Player player, string label, int deathEpoch, int deaths, byte deathKind = InstanceProtocol.DeathKindNormal) => SendWorldBatch(player, [], admission =>
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife != 0 || player.IncomingHitEpoch != deathEpoch) return null;
        var records = new WorldRecordBuilder(player, admission);
        Note(label);
        // main hides the mini life bar on death and shows it again once the resurrect fade is over; kept as it is.
        SetStats(player, player.Id, [(Stat.HideMiniLifeBar, 1)]);
        // The official death order, measured on 12 official 3.29.3b captures, in one frame (the killing hit already
        // sent life 0 before this frame): the is_dead row, the message naming the dead character, the death screen
        // carrying the death count, the alive-state row, component 4, then component 6 with the experience. The
        // message and the death screen carry no object header, so they go out immediately, not as world records
        // (RecordOrder throws on them); the frame's world records keep their native order at the frame end.
        records.World(player.Id, InstanceEntities.StatsUpdate(player.Id, [(Stat.IsDead, 1)]));
        records.Immediate(InstanceProtocol.DeathMessage(CharacterName(player)));
        records.Immediate(InstanceProtocol.DeathScreen(DeathScreenFlags(player), (ushort)Math.Clamp(deaths, 0, ushort.MaxValue)));
        records.World(player.Id, InstanceProtocol.AliveState(player.Id, 0xfffffffe, dead: true));
        records.World(player.Id, InstanceEntities.ComponentUpdate(player.Id, 4, [0x01]));
        records.World(player.Id, InstanceEntities.PlayerExperienceUpdate(player.Id, player.Character.Experience));
        return records.Build();
    });

    public static int ReservedMana(Player player)
    {
        EnsureReservationInputs(player);
        return ReservedManaFor(player, player.Pools);
    }

    static int ReservedManaFor(Player player, CharacterStats.Pools pools)
    {
        long reserved = (long)AuraCatalog.RequiredMana(pools, player.Auras.Values)
            + PetrifiedBlood.RequiredMana(pools, player.PetrifiedBlood)
            + PlacedSkills.Reserved(pools, player.Placed.All.Values, false)
            + CooldownTriggerReservation(player, life: false)
            + CraftedAspectsReservedMana(player, pools);
        return (int)Math.Min((long)pools.Mana, Math.Min(int.MaxValue, reserved));
    }

    public static int UnreservedMana(Player player) => Math.Max(0, (int)player.Pools.Mana - ReservedMana(player));

    // Pure preview for proposed or current aura sets. Never changes current Life or the advertised cap.
    public static LifeReservation.Value LifeReservationFor(Player player, IEnumerable<AuraCatalog.Aura> auras)
        => LifeReservation.Of(player.Pools, player.QualifiedItemLifeReservationPercent, auras,
            AdditionalLifeReservation(player));

    public static LifeReservation.Value LifeReservationOf(Player player)
    {
        if (player.StatSourcesCache is { } qualified)
            PublishQualifiedItemLifeReservationPercent(player, qualified.Key.QualifiedItemLifeReservationPercent);
        int itemPercent = player.QualifiedItemLifeReservationPercent;
        var value = LifeReservation.Of(player.Pools, itemPercent,
            player.Auras.Values, AdditionalLifeReservation(player));
        if (player.PlayerLifeCap != value.Unreserved)
        {
            player.PlayerLifeCap = value.Unreserved;
            ReservedLifeLimitsChanged(player);
        }
        // Authoritative resource paths reconcile the usable cap under the combat lock.
        player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, value);
        return value;
    }
    public static int ReservedLife(Player player) => LifeReservationOf(player).Reserved;
    public static uint LifeCap(Player player) => (uint)LifeReservationOf(player).Unreserved;

    // Every player Life pool update carries the shared owner's reserved amount split into flat (+0x24) and percent bp (+0x2a).
    public static byte[] PlayerLifeUpdate(Player player, byte deathKind = InstanceProtocol.DeathKindNormal)
    {
        var (flatLife, lifeBp) = ReservedLifeWire(player);
        return InstanceProtocol.LifeUpdate(player.Id, player.PlayerLife, flatLife,
            u2a: lifeBp, u2c: player.PlayerLife == 0 ? deathKind : InstanceProtocol.DeathKindNormal);
    }

    // The player's pools go out through the Life component at the frame's end (AreaLife), with their reserved amounts.
    // An explicit send is for a client that changed its own pools ahead of the server (a cost it paid and was given back,
    // Eldritch Battery): they are written even unchanged. The aura records an aura change brings go with it.
    public static Task SendPlayerMana(Player player,
        string? log = null) => SendPlayerMana(player, log, lifeToo: true);

    // lifeToo false: the recovery step resends only what it changed (mana); the client predicted no Life write for its
    // regeneration. A separate overload, so the two-argument signature mods call stays as it was.
    public static async Task SendPlayerMana(Player player, string? log, bool lifeToo)
    {
        if (lifeToo) player.Frames.Area?.Life.Resend(player); else player.Frames.Area?.Life.ResendPools(player);
        Note(log);
        if (!player.Closed && !player.LeavingArea && !player.RageRetired)
            await SendWorldRecords(player, player.Id, () => WithOwnAuraRecords(player, () => []), null);
        await SendPlayerEnergyShield(player);
    }

    // A paid skill's Life cost, then its mana update.
    /// <summary>Writes the player's pools at the frame's end even unchanged (the client predicted them); no records now.</summary>
    public static byte[][] PoolsResent(Player player) { player.Frames.Area?.Life.Resend(player); return []; }

    public static Task SendSkillCost(Player player, uint lifeCost, string? log) => SendPlayerMana(player, log);

    // The Lifetap buff's client instance: it is added by the mana publication after a supported skill's cost (the
    // same send gate as the other own buffs) and is removed here when its countdown runs out.
    public static Task SendLifetap(Player player) =>
        SendWorldRecords(player, player.Id, () =>
        {
            if (player.Closed || player.LeavingArea || player.RageRetired
                || (!player.Connection.PlayerObjectCreated && !player.Connection.PlayerSent)) return null;
            if (player.Lifetap.Until > AreaTime(player))
                PresentIn(player, player.Lifetap.Until - AreaTime(player));
            return Lifetap.PresentationRecords(player);
        });

    // The client's Life step reads life_recovery_per_minute and cannot know Petrified Blood's Low Life cap or a
    // "cannot recover above X%" ceiling. Send 0 while the pool is at or above the boundary and the real modelled rate once it is below, so the local prediction
    // and the server agree. Pool updates themselves remain authoritative whole points.
    public static Task SendPetrifiedBloodRecoveryRate(Player player, bool blocked) => SendWorldRecord(player, player.Id, [], null, atGate: () =>
        {
            if (player.Closed || player.LeavingArea || player.RageRetired) return null;
            uint key = Stat.LifeRecoveryPerMinute;
            int value = blocked ? 0 : CharacterPlayerStats(player).GetValueOrDefault(key);
            PlayerStatsUpdateAtGate(player, [(key, value)]);
            return null;
        });

    // Energy Shield's recovery rate (the client's prediction between pool updates; the pool itself is the Life component).
    public static Task SendPlayerEnergyShield(Player player) =>
        SendWorldRecords(player, player.Id, () =>
        {
            if (!player.CanPublishToArea || player.RageRetired) return null;
            var stats = CharacterPlayerStats(player);
            int Get(uint key) => stats.GetValueOrDefault(key);
            if (player.PlayerLife == 0) player.EnergyShield.Empty();
            // A client paying its costs from Energy Shield (Eldritch Battery) refills only with a recharge rate to predict.
            // The server's recharge runs whenever no damage came within the delay, full or not, so the rate goes out then
            // too (live 2026-11-13: the globe stayed below full after a cast with no rate).
            bool active = player.EnergyShield.Recharging || Get(Stat.KeystoneEldritchBattery) != 0
                && player.EnergyShield.RechargeReady(AreaTime(player), Get);
            double now = AreaTime(player);
            bool zeroed = player.PlayerLife == 0 || player.TrapDegenPerSecond > 0 || player.IncomingAilments.Bleeding(now);
            double lifeToEs = zeroed ? 0 : PanelStats.LifeRegeneration(
                PanelStats.WhileMoving(Get, player.Walk.Moving(now)),
                player.Pools.Life, player.Pools.EnergyShield, LifeRegenerationKeystoneFactor(Get)).EnergyShield;
            int rate = zeroed ? 0 : (int)Math.Round(
                EnergyShield.PredictionPerMinute(player.Pools.EnergyShield, Get, active) + lifeToEs);
            // The client's step only stops at the maximum: at a lower recovery ceiling (Ghost Dance, Divine Shield) it gets 0, and the
            // pool goes out again once, for a globe the old rate had already carried past the ceiling.
            rate = EnergyShieldRecoveryRateToSend(player, stats, rate);
            SetStats(player, player.Id, [(Stat.EnergyShieldRecoveryPerMinute, rate)]);
            return null;
        }, "0x01b3 player energy shield recovery rate", sync: "energy-shield");

    // The base mana a gem skill costs at its level (its mana_cost stat), before supports: the client spends it at the
    // start of every use, including a use that becomes a walk (attack-move), so the cost the server gives back must be
    // known outside the supported gem (ManaCostTests pins Holy Strike's 6).
    public static uint ManaCost(StatCatalog stats, SkillCatalog skills, int effect, int level, int quality) =>
        Stat.ManaCost is var k ? (uint)skills.EffectStats(effect, level, quality).Where(kv => kv.Item1 == k).Select(kv => kv.Item2).FirstOrDefault() : 0;

    // What a use of the skill costs now (PayMana's rules), and whether the player can pay it. Called in the area's frame.
    // cost is the whole Mana cost; fromEs is the part paid from Energy Shield by Eldritch Battery or a socketed-skill
    // modifier, after the skill's own Energy Shield cost (es).
    static bool SkillCostLocked(Player player, ushort skillId, SupportedGem supported, out uint cost, out int life,
        out uint es, out uint fromEs, out int rage, out IReadOnlyDictionary<uint, int> playerStats, int costPercent = 100,
        double channelSeconds = 0, bool allowDead = false)
    {
        if (!MayPaySkillCost(player, allowDead))
        {
            cost = es = fromEs = 0;
            life = rage = 0;
            playerStats = System.Collections.Frozen.FrozenDictionary<uint, int>.Empty;
            return false;
        }
        playerStats = SupportedStats(player, skillId);
        int focusedPercent = channelSeconds < 1 ? 100 : FocusedChannelCostPercent(channelSeconds,
            supported.Stats.GetValueOrDefault(Stat.SupportFocusChannelCostPlusPctFinalPerSecondChannellingUpTo100Pct));
        return SkillCostLocked(player, supported.Effect, supported.Stats, playerStats, out cost, out life,
            out es, out fromEs, out rage, costPercent, focusedPercent, allowDead);
    }

    static bool MayPaySkillCost(Player player, bool allowDead = false) => (CombatLifetime is null || CurrentGameRules)
        && !player.Closed && !player.LeavingArea && !player.RageRetired && (allowDead || player.PlayerLife > 0);

    static bool SkillCostLocked(Player player, int effect, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> playerStats, out uint cost, out int life, out uint es, out uint fromEs,
        out int rage, int costPercent = 100, int focusedPercent = 100, bool allowDead = false, bool quoteOnly = false)
    {
        cost = 0;
        life = 0;
        es = 0;
        fromEs = 0;
        rage = 0;
        if (!MayPaySkillCost(player, allowDead))
            return false;
        int Read(uint stat) => playerStats.GetValueOrDefault(stat);
        var skills = SkillsFor(player);
        bool channelled = skills.IsChannelled(effect);
        cost = (uint)Math.Max(0, Read(Stat.ManaCost));
        int Own(uint key) => own.GetValueOrDefault(key);
        // The merged base includes percentage-of-pool costs and gem support multipliers. Focused scales this
        // payment before flat total-cost reductions; use the normal cached cost for every unmodified payment.
        if (focusedPercent != 100 && Own(Stat.NoManaCost) == 0
            && (playerStats.TryGetValue(Stat.BaseManaCost, out int focusBase) || own.TryGetValue(Stat.ManaCost, out focusBase)))
            cost = (uint)ManaRecoveryRules.Cost(focusBase, Read, channelled,
                ScopedManaCostMore(player, SkillCostMore(player, own), skills.HasType(effect, "Lightning"), Read),
                applyManaEfficiency: true, focusedPercent);
        int nativeLife = Math.Max(0, Read(Stat.LifeCost));
        int convertedLife = 0;
        int petrifiedLife = 0;
        // Blood Magic (the keystone, or an item that grants it): every skill's Mana cost becomes a Life cost.
        // Lifetap Support's conversion and Petrified Blood's share do not stack on top of it, since the Mana cost
        // it would divide no longer exists.
        if (Lifetap.ConvertsCostToLife(own, playerStats, skills.IsAttack(effect)))
        {
            // Lifetap pays the whole cost as Life. Petrified Blood's share of a Mana cost that no longer exists is
            // therefore zero: the two conversions do not stack into 140%.
            convertedLife = (int)Math.Min(cost, int.MaxValue);
            cost = 0;
        }
        else
        {
            int lifeBasis;
            if (Read(Stat.MarkSkillsCostNoMana) != 0 && skills.HasType(effect, "Mark"))
            {
                cost = 0;
                lifeBasis = 0;
            }
            else if (ManaRecoveryRules.LifeCostSplitPct(Read, skills.IsAttack(effect)) is int split and > 0
                && (own.TryGetValue(Stat.ManaCost, out int baseMana)
                    || (Own(Stat.BaseManaCostPct) > 0 && (baseMana = Read(Stat.BaseManaCost)) > 0)))
            {
                if (focusedPercent != 100) baseMana = playerStats.GetValueOrDefault(Stat.BaseManaCost, baseMana);
                (int remainingMana, lifeBasis, convertedLife) = ManaRecoveryRules.SplitCostToLife(
                    baseMana, Read, channelled,
                    ScopedManaCostMore(player, SkillCostMore(player, own), skills.HasType(effect, "Lightning"), Read), split, focusedPercent);
                cost = (uint)remainingMana;
            }
            else
            {
                lifeBasis = Own(Stat.NoManaCost) != 0 ? 0
                    : playerStats.GetValueOrDefault(Stat.BaseManaCost, Own(Stat.ManaCost));
            }
            petrifiedLife = Read(Stat.BaseSkillsCostEsInsteadOfManaLife) != 0
                || NoManaCostFor(player, Read(Stat.NoManaCost))
            || CriticalOnLowLife(player, playerStats)
                ? 0 : PetrifiedBloodLifeCost(player, lifeBasis);
        }
        if (nativeLife > 0 && BloodCharges.Uses(Own))
        {
            int bloodCharges = SkillDynamic.RecordInt(SkillDynamicKey.BloodCharges, player.BloodCharges);
            nativeLife = (int)Math.Min(int.MaxValue, Math.Round(nativeLife
                * BloodCharges.More(Own(BloodCharges.CostPerCharge), bloodCharges)));
        }
        if (focusedPercent != 100)
            nativeLife = ActorScale.Saturate((long)nativeLife * focusedPercent / 100);
        life = (int)Math.Min(int.MaxValue, (long)nativeLife + convertedLife + petrifiedLife);
        if (life > 0 && Read(Stat.SkillLifeCostPlusPctFinalWhileOnLowLife) is var lowLifeCost and not 0
            && CriticalOnLowLife(player, playerStats))
            life = LowLifeSkillCost(life, lowLifeCost);
        if (life > 0) life = ManaRecoveryRules.AdjustTotalLifeCost(life, Read, channelled);
        if (cost > 0 && NoManaCostFor(player, Read(Stat.NoManaCost))) cost = 0;
        es = (uint)Math.Max(0, Read(Stat.EsCost));
        int rageEfficiency = Read(Stat.BaseRageCostEfficiencyPlusPct)
            + (skills.IsAttack(effect) ? Read(Stat.BaseAttackSkillCostEfficiencyPlusPct) : 0);
        rage = ManaRecoveryRules.ResourceCost(ChainbreakerRageCost(Read), rageEfficiency);
        if (focusedPercent != 100)
        {
            es = (uint)((long)es * focusedPercent / 100);
            rage = (int)((long)rage * focusedPercent / 100);
        }
        // Whispers of Infinity (base_skills_cost_es_instead_of_mana_life): the final Mana and Life costs, after every
        // other conversion and Focused Channelling scaling, are paid as Energy Shield instead.
        if (Read(Stat.BaseSkillsCostEsInsteadOfManaLife) != 0 && (cost > 0 || life > 0))
        {
            es = (uint)Math.Min(uint.MaxValue, (long)es + cost + life);
            cost = 0;
            life = 0;
        }
        if (costPercent != 100)
        {
            cost = (uint)((long)cost * costPercent / 100);
            life = (int)((long)life * costPercent / 100);
            es = (uint)((long)es * costPercent / 100);
            rage = (int)((long)rage * costPercent / 100);
        }
        if (quoteOnly) return true;
        if (es > player.EnergyShield.Current
            || rage > 0 && player.Rage.Read(ProjectileWorldTime(player), RageStats.Inputs(player, Read)).Spendable < rage)
            return false;
        bool Has(uint name) => Read(name) != 0;
        if (Own(Stat.SpendEnergyShieldForCostsBeforeMana) != 0
            || Has(Stat.VirtualSpendEnergyShieldForCostsBeforeMana) || Has(Stat.KeystoneEldritchBattery))
            fromEs = Math.Min(cost, player.EnergyShield.Current - es);
        uint manaDue = cost - fromEs;
        bool ignoresInsufficientMana = (Read(Stat.MeleeAttacksUsableWithoutManaCost) != 0
                && skills.IsAttack(effect) && skills.IsMelee(effect))
            || (Read(Stat.ReclaimedMalevolenceNotableAbyssHypnotic) != 0 && skills.IsSpell(effect))
            || Read(Stat.SkillUsableWithInsufficientMana) != 0;
        if (ignoresInsufficientMana && manaDue > player.PlayerMana)
        {
            // Insufficient Mana doesn't prevent the use: pay the Mana that is there instead of refusing it.
            cost = fromEs + player.PlayerMana;
            manaDue = player.PlayerMana;
        }
        return player.PlayerMana >= manaDue && !(life > 0 && player.PlayerLife <= (uint)life);
    }

    // Whether the player can pay a use of the skill now: checked before a use's admission spends a cooldown use or a
    // bypass charge, or moves the player (TryBeginCooldownUseCore), so a refused payment leaves them as they were.
    public static bool CanPaySkillCost(Player player, ushort skillId)
    {
        var supported = SupportedSkill(player, skillId);
        return SkillCostLocked(player, skillId, supported, out _, out _, out _, out _, out _, out _)
            && (!PlacedKind(supported).Mine || CanReserveMineThrow(player, skillId, supported));
    }

    // A gem skill's mana cost at the gem's level (its mana_cost stat), paid when the cast starts, plus Petrified
    // Blood's base life cost while it runs and the player is not on Low Life. Lifetap Support replaces the whole
    // mana cost with Life. An Energy Shield cost (es_cost) is paid from Energy Shield, and Eldritch Battery pays the
    // Mana cost from what Energy Shield is left before Mana. False when the player lacks the pool it actually uses.
    // cost is what Mana paid, and only that is Mana spent (ManaSpentLocked: Ravenous Passion's Rage, recoup): the part
    // Energy Shield paid is not (a player's test, 2025: Indigon did not count it; no official statement found).
    public static bool PayMana(Player player, ushort skillId, out uint cost, out uint lifeCost) =>
        PayMana(player, skillId, out cost, out lifeCost, 100);

    internal static bool PayMana(Player player, ushort skillId, out uint cost, out uint lifeCost, int costPercent,
        bool useSpell = true, ChargeType? cooldownBypass = null, bool triggered = false, bool upfront = true, bool allowDead = false) =>
        PayMana(player, skillId, out cost, out lifeCost, costPercent, 0, useSpell, cooldownBypass, triggered, upfront, allowDead);

    internal static bool PayMana(Player player, ushort skillId, out uint cost, out uint lifeCost, int costPercent,
        double channelSeconds, bool useSpell = true, ChargeType? cooldownBypass = null, bool triggered = false, bool upfront = true, bool allowDead = false)
    {
        var supported = SupportedSkill(player, skillId);
        var own = supported.Stats;
        if (triggered && own.GetValueOrDefault(Stat.NoCost) != 0)
            costPercent = 0;
        lifeCost = 0;
        if (!SkillCostLocked(player, skillId, supported, out uint manaCost, out int life, out uint es, out uint fromEs,
                out int rage, out var playerStats, costPercent, channelSeconds, allowDead))
        {
            cost = 0;
            return false;
        }
        bool castOnDeath = allowDead && player.PlayerLife == 0;
        if (!PayResolvedSkillCostLocked(player, playerStats, manaCost, life, es, fromEs, rage,
                cooldownBypass, out cost, out lifeCost)) return false;
        ApplyPaidSupportCostsLocked(player, skillId, own, cost, life);
        if (es > 0 && GameServer.Core.Diagnostics.ServerTrace.Skills
            && playerStats.GetValueOrDefault(Stat.BaseSkillsCostEsInsteadOfManaLife) != 0)
            Console.WriteLine($"[gateway] {CharacterName(player)}: skill 0x{skillId:x4} cost paid as Energy Shield (Whispers): es={es} left={player.EnergyShield.Current}");
        uint lifePaid = lifeCost;
        if (upfront && useSpell && lifeCost > 0 && CastingSpell(player, supported.Effect))
            RecordBloodPhylacterySpellLifeSpent(player, (int)Math.Min(int.MaxValue, lifeCost), playerStats);
        if (useSpell) lifeCost += SacrificeItemLifeLocked(player, supported.Effect, playerStats, triggered);
        if (lifePaid > 0) CorruptingFeverOnLifeSpentLocked(player, lifePaid, skillId, AreaTime(player));
        if (lifeCost > 0) PresentStats(player);
        ConsumeCombatRush(player, skillId, supported, AreaTime(player));
        if (upfront && !triggered) TryLoseFrenzyChargeOnTravelSkillUse(player, supported.Effect, playerStats);
        // Kitava's Thirst requires a use or trigger. Channel ticks still pay a discrete cost.
        if (upfront && (cost > 0 || life > 0)) QueueKitavaCostTrigger(player, supported, cost, life, playerStats);
        return SettleSkillPaymentLocked(player, supported.Effect, cost, (long)cost + life + es + fromEs + rage,
            playerStats) || castOnDeath;
    }

    static bool PayResolvedSkillCostLocked(Player player, IReadOnlyDictionary<uint, int> playerStats, uint manaCost,
        int life, uint es, uint fromEs, int rage, ChargeType? cooldownBypass, out uint cost, out uint lifeCost)
    {
        lifeCost = 0;
        double rageAt = 0;
        RageState.Inputs rageInputs = default;
        if (rage > 0)
        {
            rageAt = ProjectileWorldTime(player);
            rageInputs = RageStats.Inputs(player, playerStats.GetValueOrDefault);
            if (player.Rage.Read(rageAt, rageInputs).Spendable < rage)
            {
                cost = 0;
                return false;
            }
        }
        if (cooldownBypass is { } charge && !ChargesOf(player).Spend(charge))
        {
            cost = 0;
            return false;
        }
        if (rage > 0 && !player.Rage.Spend(rage, rageAt, rageInputs))
            throw new InvalidOperationException("Chainbreaker Rage cost changed inside admission");
        if (es + fromEs > 0)
        {
            player.EnergyShield.Spend(es + fromEs);
            if (ReadShaperMemoryVariant(playerStats) != 0)
                RecordShaperMemoryEnergyShieldLocked(player, es + fromEs, playerStats);
            // The client paid it from its own Energy Shield too: the pool goes out even when recharge has already brought
            // it back to the last value written (live 2026-11-13: the globe stayed at 5249/5324 while the server was full).
            player.Frames.Area?.Life.Resend(player);
        }
        cost = manaCost - fromEs;
        player.PlayerMana -= cost;
        if (life > 0)
        {
            player.PlayerLife -= (uint)life;
            lifeCost = (uint)life;
            player.RecentEvents.RecordAmount(StatConditions.SpentLife, ProjectileWorldTime(player), lifeCost);
        }
        if (lifeCost > 0) LifeSpentForArcaneSurge(player, lifeCost, playerStats, AreaTime(player));
        ManaSpentLocked(player, cost, playerStats);
        return true;
    }

    // Shared supported spell timing, before the new-action frame limit or an integer-ms wait is applied.
    static SpellCastTiming? SpellTimingFor(Player player, int effect, ushort skillId)
    {
        // From the skill's gem and the stats only: kept with the skills (ActiveSkills).
        if (BuildScopeOf(player) is not { Building: true } && CurrentActiveSkills(player) is { } current)
        {
            if (skillId != 0 && SupportedSkill(player, skillId) is { } supported && supported.Effect == effect)
                return current.SkillGraphOf(player, skillId, supported).Timing;
            if (!current.SpellTimings.TryGetValue(effect, out var known))
                current.SpellTimings[effect] = known = SpellTimingNow(player, effect, skillId);
            return known;
        }
        return SpellTimingNow(player, effect, skillId);
    }

    static SpellCastTiming? SpellTimingNow(Player player, int effect, ushort skillId)
    {
        var own = skillId == 0 ? new Dictionary<uint, int>() : SupportedSkill(player, skillId).Stats;
        var playerStats = CharacterPlayerStats(player);
        var merged = new SkillStatMap(playerStats, BuildScopeOf(player)?.CurrentTracker);
        MergeSkillStatsInto(merged.GetValueOrDefault, merged.Set, own);
        return SpellTiming(player, effect, playerStats.GetValueOrDefault, own.GetValueOrDefault, merged.GetValueOrDefault);
    }

    // A spell's cast time from the player's stats, the skill's own and the two merged (a skill graph's rule reads them).
    static SpellCastTiming? SpellTiming(Player player, int effect, Func<uint, int> playerStat, Func<uint, int> own, Func<uint, int> merged)
    {
        var skills = SkillsFor(player);
        bool unmodified = own(Stat.SpellCastTimeCannotBeModified) != 0
            || SpellCastTiming.IsCastTimeUnmodified(skills, effect);
        int speed = 0;
        if (!unmodified)
        {
            speed = playerStat(Stat.CastSpeedPlusPct) + own(Stat.BaseCastSpeedPlusPct);
            speed += BrandCastSpeedBonusPct(player, effect, playerStat, own)
                + TaggedCastSpeedBonusPct(player, effect, playerStat, own);
            speed = FinalCastSpeedPct(merged, player, speed);
        }
        return own(Stat.BaseSpellCastTimeMsOverride) is int basis and > 0
            ? SpellCastTiming.Calculate(basis, speed) : SpellCastTiming.ForSkill(skills, effect, speed);
    }

    static int TaggedCastSpeedBonusPct(Player player, int effect, Func<uint, int> playerStat, Func<uint, int> own)
    {
        int Total(uint stat) => ActorScale.Saturate((long)playerStat(stat) + own(stat));
        var skills = SkillsFor(player);
        int ElementSpeed(string type, uint stat) => Total(stat) is int value and not 0 && skills.HasType(effect, type) ? value : 0;
        return (skills.HasType(effect, "AppliesCurse") ? Total(Stat.CurseCastSpeedPlusPct) : 0)
            + (skills.HasType(effect, "Mark") ? Total(Stat.MarkSkillCastSpeedPlusPct) : 0)
            + (skills.HasType(effect, "Link") ? Total(Stat.LinkSkillCastSpeedPlusPct) : 0)
            + (Total(Stat.PactCastSpeedPlusPct) is int pact and not 0 && skills.HasType(effect, "Pact") ? pact : 0)
            + ElementSpeed("Fire", Stat.CastSpeedForFireSkillsPlusPct)
            + ElementSpeed("Cold", Stat.CastSpeedForColdSkillsPlusPct)
            + ElementSpeed("Lightning", Stat.CastSpeedForLightningSkillsPlusPct)
            + ElementSpeed("Minion", Stat.CastSpeedForMinionSkillsPlusPct)
            + JewelRound5CastSpeedBonusPct(skills, effect, playerStat, own)
            + (Supports.Of(effect)?.Types.Contains(120) == true ? Total(Stat.RetaliationSkillSpeedPlusPct) : 0)
            + TaggedAttackAndCastSpeedPct(skills, effect, playerStat, own);
    }

    static readonly (string Type, uint Speed)[] SkillTypeSpeeds =
    [
        ("Physical", Stat.AttackAndCastSpeedPlusPctWithPhysicalSkills),
        ("Fire", Stat.AttackAndCastSpeedPlusPctWithFireSkills),
        ("Cold", Stat.AttackAndCastSpeedPlusPctWithColdSkills),
        ("Lightning", Stat.AttackAndCastSpeedPlusPctWithLightningSkills),
        ("Chaos", Stat.AttackAndCastSpeedPlusPctWithChaosSkills),
    ];

    static int TaggedAttackAndCastSpeedPct(SkillCatalog skills, int effect, Func<uint, int> get, Func<uint, int>? own = null)
    {
        long Get(uint stat) => (long)get(stat) + (own?.Invoke(stat) ?? 0);
        long speed = 0;
        foreach (var (type, stat) in SkillTypeSpeeds)
            if (Get(stat) is long value and not 0 && skills.HasType(effect, type)) speed += value;
        if (Get(Stat.AttackAndCastSpeedPlusPctWithShieldSkills) is long shield and not 0 && skills.RequiresShield(effect))
            speed += shield;
        if (Get(Stat.AttackAndCastSpeedPlusPctWithChannellingSkills) is long channel and not 0 && skills.IsChannelled(effect))
            speed += channel;
        if (Get(Stat.AttackAndCastSpeedPlusPctWithElementalSkills) is long elemental and not 0
            && (skills.HasType(effect, "Fire") || skills.HasType(effect, "Cold") || skills.HasType(effect, "Lightning")))
            speed += elemental;
        return ActorScale.Saturate(speed);
    }

    // A genuine spell's final server wait; native actions instead receive the unadjusted base milliseconds.
    // Null refuses an invalid/unrepresentable cast rather than turning it into an immediate hit.
    public static int? CastMs(Player player, int effect, ushort skillId = 0)
    {
        if (SpellTimingFor(player, effect, skillId)?.DurationMilliseconds is not int duration) return null;
        // A new action starts at most once per server frame (30/s); channelling repeats are exempt and use their own
        // interval. Keep the fractional tick and round the final wait up to whole milliseconds.
        double seconds = Math.Max(TickSeconds, duration / 1000.0 / PlayerActionFactor(player));
        return (int)Math.Min(int.MaxValue, Math.Ceiling(seconds * 1000));
    }

    // cast_speed_+% is the total (PanelStats: base_cast_speed_+% and attack_and_cast_speed_+% are already in it).
    public static int CastSpeedPct(IReadOnlyDictionary<uint, int> stats) =>
        Stat.CastSpeedPlusPct is var k ? stats.GetValueOrDefault(k) : 0;

    // "More" cast speed on the summed increases (the skill's own included), as the client's cast_speed_+% calculator
    // 0x1427101c0: round((increased + 100) × (final + 100) / 100 − 100), at least −99. Its combined final (0x14270ed40)
    // multiplies max(0, 1 + v / 100) of each source below in single precision and in this order, then rounds:
    // Spell Echo's support_multicast_cast_speed_+%_final, the totem supports' only off a totem, Fanaticism's only for a
    // hand-cast spell, the Frostbolt one at most +200%, the metamorphosis boss's in permyriad. A module's own sources
    // (GameEvents.CastSpeedMore) multiply after Fanaticism's, where the client has the one of a class a module gives; a
    // call without a player (bare stats) has none. A total of −100% or less keeps its existing refusal.
    static int FinalCastSpeedPct(Player player, IReadOnlyDictionary<uint, int> stats, int increased) =>
        FinalCastSpeedPct(name => name is var k ? stats.GetValueOrDefault(k) : 0, player, increased);

    public static int FinalCastSpeedPct(Func<uint, int> get, Player? player, int increased)
    {
        if (increased <= -100) return increased;
        static float Factor(int value, float scale = 100) => Math.Max(0, (value + scale) / scale);
        float Final(uint name) => Factor(get(name));
        bool totem = get(Stat.IsTotem) != 0, handCast = get(Stat.CastingSpell) != 0 && get(Stat.IsNotHandCast) == 0;
        float modules = 1;
        if (player is not null && get(Stat.CastSpeedPlusPctFinalWhileHoldingFishingRod) != 0)
            modules *= Factor(PhreciaNodeStats.CastSpeedWithFishingRodUnlessMod(player, get));
        if (player is not null && GameEvents.CastSpeedMore.Any)
            foreach (var run in GameEvents.CastSpeedMore.For(player)) modules *= Factor(run(player, get));
        float final = Final(Stat.ActiveSkillCastSpeedPlusPctFinal) * 100 * Final(Stat.RighteousFireCastSpeedPlusPctFinal)
            * Final(Stat.SuppressingFireDebuffCastSpeedPlusPctFinal) * Final(Stat.SupportMulticastCastSpeedPlusPctFinal)
            * Final(Stat.EchoingShrineCastSpeedPlusPctFinal) * Final(Stat.EssenceSupportAttackAndCastSpeedPlusPctFinal)
            * Final(Stat.WeaponTreeCastSpeedPlusPctFinalInMainHand) * Final(Stat.WeaponTreeCastSpeedPlusPctFinalInOffHand)
            * Final(Stat.CoveredInSpidersAttackAndCastSpeedPlusPctFinal)
            * (totem ? 1 : Final(Stat.SupportSpellTotemCastSpeedPlusPctFinal)) * (totem ? 1 : Final(Stat.SupportCrabTotemCastSpeedPlusPctFinal))
            * Factor(Math.Min(200, get(Stat.CastSpeedPlusPctFinalPerFrostboltDestroyedRecently) * get(Stat.NumberOfFrostboltsDestroyedRecently)))
            * (handCast ? Final(Stat.FanaticismHandCastSpeedPlusPctFinal) : 1)
            * modules
            * Factor(get(Stat.MetamorphosisBossCastSpeedPlusPctFinalPermyriad), 10000) * Final(Stat.CastSpeedPlusPctFinalForMinion) - 100;
        int more = (int)MathF.Round(final, MidpointRounding.AwayFromZero);
        if (more == 0) return increased;
        float total = (increased + 100) * Factor(more) - 100;
        return Math.Max(-99, (int)MathF.Round(total, MidpointRounding.AwayFromZero));
    }

    // Righteous Fire (GrantedEffects RighteousFire): casting it puts the righteous_fire buff (BuffDefinitions row 12: the
    // flames around the player, BuffVisuals 15) on the player with S→C 0x1c1. While it lasts the player burns for 90% of
    // maximum life per second, nonlethal (base_nonlethal_fire_damage_%_of_maximum_life_taken_per_minute 5400), and enemies
    // within its radius (active_skill_base_area_of_effect_radius 18 cells at level 1, plus their size) take 70% of the
    // player's maximum life per second as fire damage (base_righteous_fire_%_of_max_life_to_deal_to_nearby_per_minute 4200)
    // and carry the righteous_fire_aura buff (row 13). It ends at death or on leaving the area; casting it again does nothing.
    public static bool IsRighteousFire(int effect) => IsRighteousFireEffect(Skills.EffectId(effect));

    static (int Life, int Shield, int Mana) RighteousFireDamageRates(IReadOnlyDictionary<uint, int> stats, bool scalesWithMana)
    {
        int fallback = scalesWithMana ? 0 : 4200;
        return (stats.GetValueOrDefault(Stat.BaseRighteousFirePctOfMaxLifeToDealToNearbyPerMinute, fallback),
            stats.GetValueOrDefault(Stat.BaseRighteousFirePctOfMaxEnergyShieldToDealToNearbyPerMinute, fallback),
            stats.GetValueOrDefault(Stat.BaseRighteousFirePctOfMaxManaToDealToNearbyPerMinute));
    }

    static bool IsRighteousFireEffect(string? effect) => effect is "RighteousFire" or "RighteousFireAltX";

    static bool RighteousFireRequiresMana(Player player, int effect) =>
        SkillsFor(player).EffectId(effect) == "RighteousFireAltX" && player.Pools.Mana == 0;

    sealed record RighteousFireDetachRecord(uint Id, byte[] Packet, bool RemovesObject = false);
    sealed record RighteousFireDetachPlan(RighteousFireState State, IReadOnlyList<RighteousFireDetachRecord> Packets);

    // The committed owner identity and physical source lease, without an outgoing-work or supported-skill query.
    private static bool RighteousFireOwnerCurrentLocked(Player player, RighteousFireState rf) =>
        ReferenceEquals(player.RighteousFire, rf) && CurrentGameRules && !player.Closed && !player.LeavingArea
        && ReferenceEquals(player.Instance, rf.Instance) && player.PlayerLife != 0
        && rf.SourceLifetime is { } lifetime && player.GemSourceLifetimes.IsCurrent(lifetime);

    // A raw player-stat projection, not another RF owner: read only the committed neutral scalar and owner guards.
    // Calling SupportedSkill/CharacterPlayerStats here would recursively rebuild the sources it is projecting.
    private static Dictionary<uint, int> WithRighteousFireBonuses(Player player, Dictionary<uint, int> sources)
    {
        var rf = player.RighteousFire;
        bool righteousFire = rf is not null && RighteousFireOwnerCurrentLocked(player, rf);
        bool alwaysIgnite = sources.GetValueOrDefault(Stat.AlwaysIgniteWhileBurning) != 0
            && (righteousFire || player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, AreaTime(player)) > 0);
        if (!righteousFire && !alwaysIgnite) return sources;
        var projected = new Dictionary<uint, int>(sources);
        void Add(uint stat, int value)
        {
            if (value != 0) projected[stat] = ActorScale.Add(stat, projected.GetValueOrDefault(stat), value);
        }
        if (righteousFire)
        {
            int effect = sources.GetValueOrDefault(Stat.BuffEffectOnSelfPlusPct);
            Add(Stat.RighteousFireSpellDamagePlusPctFinal, ScaleReceivedBuff(rf!.SpellDamageMore, effect));
            Add(Stat.SpellDamagePlusPct, ScaleReceivedBuff(rf.SpellDamageIncreased, effect));
            Add(Stat.RighteousFireCastSpeedPlusPctFinal, ScaleReceivedBuff(rf.CastSpeedMore, effect));
        }
        if (alwaysIgnite) projected[Stat.AlwaysIgnite] = 1;
        return projected;
    }

    // Resolve the supported skill once for the physical source that owns the active burn.
    private static SupportedGem? CurrentRighteousFireSkillLocked(Player player, RighteousFireState rf)
    {
        if (!RighteousFireOwnerCurrentLocked(player, rf) || rf.SourceLifetime is not { } lifetime) return null;
        using var scope = new PlayerStatScope(player, fresh: true);
        var supported = SupportedSkill(player, rf.Skill);
        var source = CurrentPlayerSkillSourceLocked(player, rf.Skill);
        return supported.Effect >= 0 && supported.RequirementsMet
            && IsRighteousFireEffect(SkillsFor(player).EffectId(supported.Effect))
            && !RighteousFireRequiresMana(player, supported.Effect)
            && source is { Active: true } && source.Effect == supported.Effect
            && source.Identity == lifetime.Key ? supported : null;
    }

    // The canonical row named by the still-current owner and lease, for profile refreshes that are not output work.
    private static bool RighteousFireSourceCurrentLocked(Player player, RighteousFireState rf) =>
        CurrentRighteousFireSkillLocked(player, rf) is not null;

    // Output and consumer work additionally retain the accepted outgoing-work guard.
    private static bool RighteousFireCurrentLocked(Player player, RighteousFireState rf) =>
        CurrentGameWork && CurrentRighteousFireSkillLocked(player, rf) is not null;

    private static bool RighteousFireRingCurrentLocked(Player player, PlayerMinions.RighteousFireRingReceipt receipt) =>
        receipt.State.Ring == receipt.Ring && receipt.State.RingArt is not null
        && RighteousFireCurrentLocked(player, receipt.State);

    // Activation and retained-profile refreshes use one radius formula: the current supported skill stats over the
    // current area player stats, as the skill is actually burning now.
    private static int RighteousFireRadius(Player player, IReadOnlyDictionary<uint, int> supported)
    {
        var stats = MergeSkillStats(AreaPlayerStats(player), supported);
        int Get(uint name, int fallback) =>
            name is var key && stats.TryGetValue(key, out int value) ? value : fallback;
        return SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius, 18),
            name => Get(name, 0), spell: true);
    }

    private static float RighteousFireRingScale(int radius, string art) =>
        (float)(radius * (250.0 / 23) / (Art.ArtRadius(art) ?? 400));

    private static byte[] RighteousFireRingCreate(uint owner, RighteousFireState rf, uint ring, (int X, int Y) at)
    {
        string art = rf.RingArt!;
        // Created awake: the create wakes it in the same frame, with nothing for a frame after it to wait for.
        var ringObject = new EffectObject(at.X, at.Y, art)
        {
            Awake = true,
            Parent = owner,
            Scale = RighteousFireRingScale(rf.Radius, art),
        };
        return InstanceEntities.CreateObject(ring, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), ringObject.Blob());
    }

    private static void QueueRighteousFireRingLocked(Player player, RighteousFireState rf, uint ring, (int X, int Y) at)
    {
        string art = rf.RingArt!;
        byte[] create = RighteousFireRingCreate(player.Id, rf, ring, at);
        var receipt = new PlayerMinions.RighteousFireRingReceipt(rf, ring);
        player.Minions.OutputQueue.Add(new(create,
            $"0x02b9 create effect 0x{ring:x} {art} at ({at.X}, {at.Y}), scale {RighteousFireRingScale(rf.Radius, art):0.###} " +
            $"for radius {rf.Radius}",
            Kind: PlayerMinions.OutputKind.RighteousFireRing, RighteousFireRing: receipt, WorldId: ring, CreatesObject: true));
    }

    // Re-reads the retained RF owner's current effect rows after a gem/passive/equipment profile mutation. The owner,
    // lease, buff ids, burning enemies, pools and owed life loss stay untouched; an invalid source uses the existing
    // detach plan. A radius change replaces only the ring and queues neutral exact-receipt presentation.
    private static void RefreshRighteousFireProfileLocked(Player player)
    {
        if (player.RighteousFire is not { } rf) return;
        if (CurrentRighteousFireSkillLocked(player, rf) is not { } supported)
        {
            if (PlanRighteousFireDetachLocked(player, rf) is { } stale)
                QueueRighteousFireCleanupLocked(player, stale, "invalid Righteous Fire source at profile recompute");
            return;
        }
        using (new PlayerStatScope(player, fresh: true))
        {
            int more = Stat.RighteousFireSpellDamagePlusPctFinal is var key
                ? supported.Stats.GetValueOrDefault(key) : 0;
            int spellIncreased = supported.Stats.GetValueOrDefault(Stat.RighteousFireSpellDamagePlusPct);
            int castSpeed = supported.Stats.GetValueOrDefault(Stat.RighteousFireCastSpeedPlusPctFinal);
            int radius = RighteousFireRadius(player, supported.Stats);
            SetRighteousFireSupportProfileLocked(player, rf, supported.Stats);
            bool changed = rf.SpellDamageMore != more || rf.SpellDamageIncreased != spellIncreased
                || rf.CastSpeedMore != castSpeed || rf.Radius != radius;
            if (!changed) return;
            rf.SpellDamageMore = more;
            rf.SpellDamageIncreased = spellIncreased;
            rf.CastSpeedMore = castSpeed;
            if (rf.Radius != radius)
            {
                if (rf.Ring is uint old)
                    player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(old),
                        $"0x02bb remove old Righteous Fire ring 0x{old:x} after radius {rf.Radius} -> {radius}", WorldId: old, RemovesObject: true));
                rf.Radius = radius;
                if (rf.RingArt is not null)
                {
                    uint ring = player.TakeObjectId();
                    rf.Ring = ring;
                    var at = player.Walk.Position(AreaTime(player));
                    QueueRighteousFireRingLocked(player, rf, ring, at);
                }
                else
                {
                    rf.Ring = null;
                }
            }
            player.Minions.StatRevision++;
        }
    }

    // Detach is synchronous and returns immutable old-id packets. The optional expected reference refuses an older
    // snapshot without consulting mutable live RF fields after the boundary.
    private static RighteousFireDetachPlan? PlanRighteousFireDetachLocked(Player player, RighteousFireState? expected)
    {
        if (player.RighteousFire is not { } rf || expected is not null && !ReferenceEquals(rf, expected)) return null;
        player.RighteousFire = null;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBurning);
        var buffs = player.Area.Buffs;
        buffs.Clear(player.Id, RighteousFireBuffRow, player.Id);
        buffs.Clear(player.Id, RighteousFireAuraBuffRow, player.Id);
        foreach (uint monster in rf.Auras.Keys) buffs.Clear(monster, RighteousFireAuraBuffRow, player.Id);
        rf.Auras.Clear();
        var packets = new List<RighteousFireDetachRecord>();
        if (rf.Ring is uint ring) packets.Add(new(ring, InstanceProtocol.RemoveObject(ring), RemovesObject: true));
        player.Minions.StatRevision++;
        return new(rf, packets);
    }

    private static void QueueRighteousFireCleanupLocked(Player player, RighteousFireDetachPlan plan, string log)
    {
        foreach (var record in plan.Packets)
            player.Minions.OutputQueue.Add(new(record.Packet, log, WorldId: record.Id, RemovesObject: record.RemovesObject));
    }

    // Leaving the area ends the fire. The ring is an area object whose create the area keeps for later joiners, and a
    // kept instance (a hideout, a map portalled back into) would replay it, unowned, to the returning player: forget it
    // there, with the burning marks on the area's monsters.
    internal static void EndRighteousFireOnLeave(Player player)
    {
        if (player.Area is not { } area) return;
        RighteousFireDetachPlan? plan;
        using (LevelUpdatesFor(player).Gate.EnterScope())
            plan = PlanRighteousFireDetachLocked(player, expected: null);
        if (plan is null) return;
        foreach (var record in plan.Packets)
            if (record.RemovesObject) PurgeAuraRing(player, area, record.Id, "righteous_fire");
    }

    // The skill_art_variation of the skill effects worn in a gem type's Cosmetics tab slots (0: none), which picks the
    // skill's art (SkillArt).
    public static int SkillArtVariation(Player player, uint gem) => WornSkillArt(player, gem) ?? 0;

    // GemSkills applies cosmetic stats in saved dictionary order, with the last value winning.
    static int? WornSkillArt(Player player, uint gem)
    {
        // The gem's skill effect cosmetic: kept with the skills (ActiveSkills), not read from the save per use.
        if (CurrentActiveSkills(player) is { } current)
        {
            if (!current.ArtVariations.TryGetValue(gem, out var known)) current.ArtVariations[gem] = known = Read();
            return known;
        }
        return Read();

        int? Read()
        {
            int? last = null;
            foreach (var value in WornSkillCosmeticValues(player, gem, Stat.SkillArtVariation)) last = value;
            return last;
        }
    }

    // Another stat of those skill effects (ground_caustic_art_variation: the caustic ground a skin leaves), 0 without one.
    public static int SkillCosmeticStat(Player player, uint gem, uint key) =>
        WornSkillCosmeticValues(player, gem, key).FirstOrDefault();

    static CosmeticEffects.Effect? SavedSkillEffect(Player player, uint gem, string key, uint hash)
    {
        var items = ItemsFor(player);
        return items.ByHash(gem) is { } type ? MtxEffects.SavedSkill(hash, type, items.Gem(type), key) : null;
    }

    static IEnumerable<int> WornSkillCosmeticValues(Player player, uint gem, uint key) =>
        CharacterSaves.SkillCosmetics(CharacterName(player)).Where(kv => CharacterSaves.SkillCosmeticGem(kv.Key) == gem)
            .SelectMany(kv => Mtx.Resolve(kv.Value) is { } r && SavedSkillEffect(player, gem, kv.Key, r.MtxTypeHash) is { } fx ? fx.Stats : [])
            .Where(st => st.Stat == key).Select(st => st.Value);

    private static bool SamePlayerSkillSource(PlayerSkillSource source, PlayerSkillSource expected) =>
        source.Id == expected.Id && source.Effect == expected.Effect
        && source.Identity == expected.Identity;

    public static async Task ActivateRighteousFire(Player player, ushort skillId,
        int effect, int level, int quality, uint gem, RighteousFireState? expectedRelight = null,
        PlayerSkillSource? expectedRelightSource = null)
    {
        RighteousFireState? state = null;
        object? area = null;
        int variation = 0;
        ushort? buffVisual = null, auraVisual = null;
        string? ringAo = null;
        string? ringArt = null;
        int initialRadius = 0;
        uint? ringId = null;
        byte[]? ringCreate = null;
        PlayerMinions.RighteousFireRingReceipt? ringReceipt = null;
        (int X, int Y) at = default;
        // The skill's supported stats and the player's are worked out before the mutation, which holds the instance's
        // Monsters lock that the area's frame waits on: under it only the checks and the state change run.
        using var statScope = new PlayerStatScope(player, fresh: true);
        var supported = SupportedSkill(player, skillId);
        var stats = AreaSkillStats(player, skillId, supported);
        int Get(uint name, int fallback) => name is var k && stats.TryGetValue(k, out int v) ? v : fallback;
        int radius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius, 18), name => Get(name, 0), spell: true);
        using (ProjectileMutation(player, advance: false))
        {
            {
                if (expectedRelight is not null
                    && (expectedRelightSource is null
                        || !ReferenceEquals(player.Instance, expectedRelight.Instance)
                        || expectedRelight.SourceLifetime is not { } expectedLifetime
                        || !player.GemSourceLifetimes.IsCurrent(expectedLifetime)
                        || expectedRelightSource.Identity != expectedLifetime.Key
                        || expectedRelight.Skill != expectedRelightSource.Id))
                    return;
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
                    || player.RighteousFire is not null)
                    return;
                var source = CurrentPlayerSkillSourceLocked(player, skillId);
                if (!supported.RequirementsMet || supported.Effect < 0
                    || !IsRighteousFireEffect(SkillsFor(player).EffectId(supported.Effect))
                    || RighteousFireRequiresMana(player, supported.Effect)
                    || source is not { Active: true } || source.Effect != supported.Effect)
                    return;
                var lifetime = CaptureGemSourceLifetimeLocked(player, source);
                if (!player.GemSourceLifetimes.IsCurrent(lifetime) || source.Identity != lifetime.Key) return;
                if (expectedRelightSource is { } expectedSource
                    && (expectedRelight is null || !SamePlayerSkillSource(source, expectedSource)
                        || !ReferenceEquals(lifetime, expectedRelight.SourceLifetime)))
                    return;

                // A worn skill effect's art and the skill's current supported stats are authoritative here, not the
                // caller's snapshot from before the action reached this mutation.
                variation = SkillArtVariation(player, source.Gem);
                buffVisual = Art.BuffVisual("righteous_fire_buff_visual", variation);
                auraVisual = Art.BuffVisual("righteous_fire_aura_visual", variation);
                ringAo = Art.Animated("righteous_fire_ring", variation)
                    ?? (variation == 0 ? RighteousFireRingAo : null);
                ushort buff = player.NextBuff++, aura = player.NextBuff++;
                uint? ring = null;
                if (ringAo is not null) ring = player.TakeObjectId();
                at = player.Walk.Position(AreaTime(player));
                area = player.Instance;
                bool scalesWithMana = SkillsFor(player).EffectId(supported.Effect) == "RighteousFireAltX";
                var rates = RighteousFireDamageRates(stats, scalesWithMana);
                state = new RighteousFireState(buff, aura, skillId,
                    DamagePctPerMinute: rates.Life,
                    BurnPctPerMinute: Get(Stat.BaseNonlethalFireDamagePctOfMaximumLifeTakenPerMinute, scalesWithMana ? 0 : 5400))
                {
                    Ring = ring,
                    Radius = radius,
                    RingArt = ringAo,
                    SpellDamageMore = Stat.RighteousFireSpellDamagePlusPctFinal is var key
                        ? supported.Stats.GetValueOrDefault(key) : 0,
                    SpellDamageIncreased = supported.Stats.GetValueOrDefault(Stat.RighteousFireSpellDamagePlusPct),
                    CastSpeedMore = supported.Stats.GetValueOrDefault(Stat.RighteousFireCastSpeedPlusPctFinal),
                    AuraVisual = auraVisual,
                    EnergyShieldBurnPctPerMinute = Get(Stat.BaseNonlethalFireDamagePctOfMaximumEnergyShieldTakenPerMinute, scalesWithMana ? 0 : 4200),
                    EnergyShieldDamagePctPerMinute = rates.Shield,
                    ManaBurnPctPerMinute = Get(Stat.BaseNonlethalFireDamagePctOfMaximumManaTakenPerMinute, 0),
                    ManaDamagePctPerMinute = rates.Mana,
                    SourceLifetime = lifetime,
                    Instance = player.Instance,
                };
                player.RighteousFire = state;
                SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBurning);
                SetRighteousFireSupportProfileLocked(player, state, supported.Stats);
                player.Minions.StatRevision++;
                // The initial create/wake/receipt are immutable originals captured in the same admission mutation. A
                // profile writer after this boundary can replace the retained ring but cannot change what this
                // activation will try to publish.
                ringArt = state.RingArt;
                initialRadius = state.Radius;
                ringId = state.Ring;
                if (ringId is uint admittedRing)
                {
                    ringCreate = RighteousFireRingCreate(player.Id, state, admittedRing, at);

                    ringReceipt = new(state, admittedRing);
                }
            }
        }
        if (state is null) return;
        StartRighteousFireBurn(player, state);
        StartRighteousFireBarrels(player, state);
        var current = state;
        string sourceLabel = current.SourceLifetime!.Key.ToString() ?? "exact";
        bool Current()
        {
            return ReferenceEquals(player.Instance, area) && RighteousFireCurrentLocked(player, current);
        }
        bool RingCurrent()
        {
            return ReferenceEquals(player.Instance, area) && RighteousFireRingCurrentLocked(player, ringReceipt!);
        }
        if (Current())
        {
            player.Area.Buffs.Set(player.Id, new(RighteousFireBuffRow, player.Id, current.Skill, Visual: buffVisual));
            // The caster burns in its own fire: righteous_fire_aura too, whose BuffVisuals (19) give a player model the
            // flaming hands (EPKFiles2 ri_fire/player.epk) and the ignite flames; the first buff only draws the ring at its feet.
            player.Area.Buffs.Set(player.Id, new(RighteousFireAuraBuffRow, player.Id, current.Skill, Visual: auraVisual));
            Note($"righteous_fire (BuffDefinitions row {RighteousFireBuffRow}) from skill 0x{current.Skill:x4}, " +
                $"art variation {variation} (BuffVisuals {buffVisual?.ToString() ?? "the row's"} / {auraVisual?.ToString() ?? "the row's"}, ring {ringAo ?? "none"}), " +
                $"exact source {sourceLabel}, radius {initialRadius}, " +
                $"{RighteousFireBaseDps(player, current, supported.Stats, self: false):0.#} base DPS to enemies, " +
                $"{RighteousFireBaseDps(player, current, supported.Stats, self: true):0.#} base DPS to the player");
        }
        // The big burning circle is not a buff visual: it is MiscAnimated RighteousFireRing, an effect object of its own
        // (EffectObject), attached to the player: the client carries it along itself, so it stays on the player whatever
        // the latency (server glides arrived a round trip behind the client's own walk).
        if (ringCreate is null) return;
        // Scale: the art is drawn for a radius of MiscAnimated __col4 world units (RighteousFireRing 400, about 37 cells of
        // 250/23 units, where the skill's base radius is 18), so it is scaled to the radius the fire burns in.
        await SendWorldCreate(player, ringId!.Value, () => RingCurrent() ? ringCreate : null,
            $"0x02b9 create effect 0x{ringId:x} {ringArt} at ({at.X}, {at.Y}), " +
            $"scale {RighteousFireRingScale(initialRadius, ringArt!):0.###} for radius {initialRadius}",
            still: RingCurrent, awaitBirth: false);
    }

    static void StartRighteousFireBarrels(Player player, RighteousFireState state)
    {
        var owner = player.Registration.Entity;
        EveryAsPlayer(player, PlayerTickMs, () => RighteousFireOwnerCurrentLocked(player, state),
            p => CampaignChests.BreakWoodenBarrels(p,
                () => !p.Paused && !InGracePeriod(p) && RighteousFireCurrentLocked(p, state), () => state.Radius),
            () => !InGracePeriod(player), stopped: () =>
            {
                if (ReferenceEquals(player.RighteousFire, state) && InterruptedBurn(player, owner) is { } burns)
                    burns.Barrels = state;
            });
    }

    public static async Task<bool> EndRighteousFire(Player player, string why, RighteousFireState? expected = null, PlayerSkillSource? expectedSource = null,
        InstanceState? expectedInstance = null)
    {
        RighteousFireDetachPlan? plan;
        {
            if (ProjectileOutputGuard.Value is { } guard && !guard()) return false;
            if (expectedSource is { } source)
            {
                using var scope = new PlayerStatScope(player, fresh: true);
                if (!CurrentGameWork || expected is null || expectedInstance is null
                    || !ReferenceEquals(player.Instance, expectedInstance)
                    || !RighteousFireOwnerCurrentLocked(player, expected)
                    || CurrentPlayerSkillSourceLocked(player, source.Id) is not { } current
                    || !SamePlayerSkillSource(current, source))
                    return false;
            }
            plan = PlanRighteousFireDetachLocked(player, expected);
        }
        if (plan is null) return false;
        await PublishRighteousFireDetach(player, plan, why);
        return true;
    }

    private static async Task PublishRighteousFireDetach(Player player, RighteousFireDetachPlan plan, string why)
    {
        for (int i = 0; i < plan.Packets.Count; i++)
        {
            var record = plan.Packets[i];
            string? log = i == 0 ? $"0x01c2 player buff {plan.State.Buff}: righteous_fire ends ({why})" : null;
            byte[]? Project()
            {
                return player.Closed || player.LeavingArea || player.RageRetired ? null : record.Packet;
            }
            if (record.RemovesObject)
                await SendWorldRemoval(player, record.Id, log, atGate: Project);
            else await SendWorldRecord(player, record.Id, record.Packet, log, atGate: Project);
        }
    }

    // A mod can add area work while the player is still in this area. The runner reuses its bindings until a subscription changes.
    // With Game_PRESENT_VERIFY=1 the presentations' check (a debug tool) runs every PlayerTickMs.
    static void StartContentTick(Player player, PlayerUpdatesState state)
    {
        var content = new GameEvents.AreaTickRunner(player);
        EveryFrameAsPlayer(player, () => PlayerUpdatesCurrent(player, state), _ => content.Run(FrameSeconds),
            needsWork: () => content.NeedsTick, stopped: () =>
            {
                if (!player.HasClient && ReferenceEquals(player.PlayerUpdatesState, state)
                    && state.Entity is { } owner && (owner.EntityOwner != player || !player.CanPublishToArea))
                {
                    // Release the lease on both displacement and absence. Only an interrupted
                    // stay of the same entity may resume in the Stats phase.
                    if (!player.LeavingArea && PlayerUpdatesCurrent(player, state))
                        InterruptedUpdates.GetOrCreateValue(owner);
                    player.RetirePlayerUpdates();
                }
                else state.Clear();
            });
        EveryAsPlayer(player, PlayerTickMs, () => PlayerUpdatesCurrent(player, state), async player =>
        {
            // Elemental Overload's diamond: the client does not expire the invisible indicator buff itself, so remove it
            // when the eight-second window ends (refreshed on each critical strike of the bound skill).
            if (player.ElementalOverloadBuff != 0 && AreaTime(player) >= player.ElementalOverloadBuffUntil)
            {
                ushort overloadBuff = player.ElementalOverloadBuff;
                player.ElementalOverloadBuff = 0;
                await SendWorldRecord(player, player.Id,
                    InstanceEntities.RemoveBuff(player.Id, overloadBuff), "0x01c2 elemental overload window ended");
                if (!PlayerUpdatesCurrent(player, state)) return;
            }
            if (state.InsanityDue > 0 && !player.Paused && !player.LeavingArea && AreaTime(player) >= state.InsanityDue)
            {
                state.InsanityDue = 0;
                if (player.PlayerLife > 0 && HasInsanityStat(player))
                {
                    state.InsanityDue = AreaTime(player) + NextInsanityDelay(AreaRng(player));
                    await FireInsanityEffect(player);
                    if (!PlayerUpdatesCurrent(player, state)) return;
                }
            }
            await SendTemporaryAuraExpiry(player);
        });
        if (VerifyPresentations)
            EveryAsPlayer(player, PlayerTickMs, () => PlayerUpdatesCurrent(player, state), player =>
                SendPlayerTickBatch(player, async () =>
                {
                    await VerifyStatPresentations(player);
                    return PlayerUpdatesCurrent(player, state);
                }));
        ReconcileInsanityEffects(player, CharacterPlayerStats(player));
    }

    // The recovery's rates are read from the stats again (a stats update marks them).
    sealed class RecoveryRateState { public volatile bool Stale = true; }
    static readonly RuleTable<PlayerUpdatesState, RecoveryRateState> RecoveryRates = new();

    static void RecoveryRatesChanged(Player player)
    {
        if (player.PlayerUpdatesState is PlayerUpdatesState updates) RecoveryRates.GetOrCreateValue(updates).Stale = true;
    }

    // Time inside [4,5), [8,9), ... since the regeneration modifier became active.
    internal static double PeriodicRegenSeconds(double elapsed)
    {
        if (elapsed <= 4) return 0;
        double sinceFirst = elapsed - 4;
        return Math.Floor(sinceFirst / 4) + Math.Min(1, sinceFirst % 4);
    }

    // One writer for continuous recovery: regeneration, flask recovery and the player's RF burn.
    // The game clock excludes pause; scheduling/network delays change the step size, never the per-second rate.
    static double DegenSeconds(DamageTakenWindow guard, DamageTakenWindow lethe, double from, double until) =>
        guard.Seconds(from, until) + (lethe.Multiplier - 1)
            * guard.Seconds(Math.Max(from, lethe.Start), Math.Min(until, lethe.End));

    internal static int ApplyGroundDegenOverTime(Player player, double recoveryFrom, double now, double seconds,
        double trapTakenFactor, DamageTakenWindow elementalWindow, bool healsElemental, Func<uint, int> incomingStat,
        ref double trapCarry, ref double physicalTrapCarry, out double elementalGroundDamage,
        IReadOnlyDictionary<uint, int>? stats = null, DamageTakenWindow lethe = default)
    {
        double legacyChaosCarry = 0;
        return ApplyGroundDegenOverTime(player, recoveryFrom, now, seconds, trapTakenFactor, elementalWindow, healsElemental,
            incomingStat, ref trapCarry, ref physicalTrapCarry, ref legacyChaosCarry, out elementalGroundDamage, out _, stats, lethe);
    }

    internal static int ApplyGroundDegenOverTime(Player player, double recoveryFrom, double now, double seconds,
        double trapTakenFactor, DamageTakenWindow elementalWindow, bool healsElemental, Func<uint, int> incomingStat,
        ref double trapCarry, ref double physicalTrapCarry, ref double legacyChaosCarry,
        out double elementalGroundDamage, out double chaosGroundDamage,
        IReadOnlyDictionary<uint, int>? stats = null, DamageTakenWindow lethe = default) =>
        ApplyGroundDegenOverTime(player, recoveryFrom, now, seconds, trapTakenFactor, elementalWindow, healsElemental,
            incomingStat, ref trapCarry, ref physicalTrapCarry, ref legacyChaosCarry,
            out elementalGroundDamage, out chaosGroundDamage, out _, stats, lethe);

    internal static int ApplyGroundDegenOverTime(Player player, double recoveryFrom, double now, double seconds,
        double trapTakenFactor, DamageTakenWindow elementalWindow, bool healsElemental, Func<uint, int> incomingStat,
        ref double trapCarry, ref double physicalTrapCarry, ref double legacyChaosCarry,
        out double elementalGroundDamage, out double chaosGroundDamage, out double stepDotDamage,
        IReadOnlyDictionary<uint, int>? stats = null, DamageTakenWindow lethe = default,
        double? finalTrapTakenFactor = null)
    {
        bool healsChaos = PlayerDamageTaken.IsHealingChaosOverTime(player, now, incomingStat);
        double effectSeconds = lethe.Seconds(recoveryFrom, now);
        double groundSeconds = lethe.Seconds(now - seconds, now);
        double elementalEffectSeconds = DegenSeconds(elementalWindow, lethe, recoveryFrom, now);
        double elementalRate = player.Degens.Elemental, fireShare = 1;
        if (player.NoBurningDamageUntil > recoveryFrom && player.Degens.Fire > 0 && elementalEffectSeconds > 0)
        {
            fireShare = DegenSeconds(GuardDamageOverTime(player, DamageType.Fire), lethe, recoveryFrom, now) / elementalEffectSeconds;
            elementalRate = Math.Max(0, elementalRate - player.Degens.Fire * (1 - fireShare));
        }
        bool observe = GameEvents.PlayerDamageOverTime.Any && !player.Immune
            && (player.Degens.Elemental > 0 || player.Degens.Other > 0);
        bool typedLightning = player.Degens.Elemental > 0
            && incomingStat(Stat.LightningDamagePctTakenFromManaBeforeLife) != 0;
        Span<double> amounts = stackalloc double[6]; // five types and the legacy unattributed share
        if (player.Degens.Elemental > 0 || player.Degens.Other > 0)
            player.Degens.GetTypedRates(amounts);
        else amounts.Clear();
        amounts[(int)DamageType.Fire] *= fireShare;

        // Known rates are already resistance-mitigated. Combine increased taken additively, then
        // apply the final modifiers for their actual type. Keep legacy rates without a type separate.
        double final = finalTrapTakenFactor ?? GroundFinal();
        double GroundFinal()
        {
            if (incomingStat(Stat.BaseCannotBeDamaged) != 0) return 0;
            double generic = Math.Max(0, 1 + ((long)incomingStat(Stat.BaseDamageTakenPlusPct)
                + incomingStat(Stat.DegenEffectPlusPct)) / 100d);
            return generic > 0 ? trapTakenFactor / generic : PlayerFinalOverTimeTakenFactor(player, incomingStat,
                player.FlaskEffects.CategoriesAt(now).Life);
        }
        double TypedRate(DamageType type, double rate) => rate <= 0 ? 0 : rate * final
            * BaseOverTimeFactor(type, incomingStat, type == DamageType.Chaos && player.InCausticCloud, 0,
                type == DamageType.Physical && player.Walk.Moving(now))
            * TypedDotFinalFactor(type, incomingStat);
        double untypedElemental = Math.Max(0, elementalRate - amounts[(int)DamageType.Fire]
            - amounts[(int)DamageType.Cold] - amounts[(int)DamageType.Lightning]);
        double untypedOther = Math.Max(0, player.Degens.Other - amounts[(int)DamageType.Chaos]);
        double elementalTotal = untypedElemental * trapTakenFactor * PlayerDamageTaken.ElementalFinalFactor(incomingStat);
        for (int i = 0; i < 5; i++)
        {
            var type = (DamageType)i;
            if (!DamageTypes.IsElemental(type)) continue;
            amounts[i] = TypedRate(type, amounts[i]);
            elementalTotal += amounts[i];
        }
        ref double typedChaos = ref amounts[(int)DamageType.Chaos];
        typedChaos = TypedRate(DamageType.Chaos, typedChaos);
        double legacyChaos = (untypedOther * trapTakenFactor + typedChaos) * groundSeconds;
        chaosGroundDamage = healsChaos ? legacyChaos : 0;
        elementalGroundDamage = elementalTotal * elementalEffectSeconds;
        double elementalDamage = healsElemental ? 0 : elementalGroundDamage;
        double legacyChaosDamage = healsChaos ? 0 : legacyChaos;
        // Only Lightning has a distinct elemental Mana-before-Life stat. Keep the normal shared carry otherwise.
        double lightningDamage = typedLightning && !healsElemental
            ? amounts[(int)DamageType.Lightning] * elementalEffectSeconds : 0;
        if (!typedLightning)
        {
            trapCarry += player.LightningGroundDotCarry;
            player.LightningGroundDotCarry = 0;
        }
        player.LightningGroundDotCarry += lightningDamage;
        trapCarry += Math.Max(0, elementalDamage - lightningDamage);
        legacyChaosCarry += legacyChaosDamage;
        double priorPhysicalTrapCarry = physicalTrapCarry;
        // Match TakenOverTime at whole-point boundaries, retaining real fractions between frames.
        static int Whole(ref double carry)
        {
            int whole = (int)Math.Clamp(Math.Floor(carry + 1e-9), 0, int.MaxValue);
            carry = Math.Max(0, carry - whole);
            return whole;
        }
        int trapWhole = Whole(ref trapCarry);
        int lightningWhole = Whole(ref player.LightningGroundDotCarry);
        int legacyChaosWhole = Whole(ref legacyChaosCarry);
        int groundWhole = ActorScale.Saturate((long)trapWhole + lightningWhole + legacyChaosWhole);
        if (observe && (elementalDamage > 0 || legacyChaosDamage > 0))
        {
            amounts[(int)DamageType.Physical] = 0; // paid separately below
            double elementalSeconds = healsElemental ? 0 : elementalEffectSeconds;
            double known = 0;
            for (int i = 0; i < 5; i++)
            {
                amounts[i] *= (i == (int)DamageType.Chaos ? (healsChaos ? 0 : groundSeconds) : elementalSeconds);
                known += amounts[i];
            }
            amounts[5] = Math.Max(0, elementalDamage + legacyChaosDamage - known);
            ReportDotShares(player, DotShares.Ground, amounts, groundWhole, now);
        }
        int lifeTrap = DamagePlayerNonChaosOverTime(player, DamageType.Fire, trapWhole, now, incomingStat,
            ref player.NonChaosDotBypassCarry, reportDamage: false);
        if (lightningWhole > 0)
            lifeTrap = ActorScale.Saturate((long)lifeTrap + DamagePlayerNonChaosOverTime(player, DamageType.Lightning,
                lightningWhole, now, incomingStat, ref player.NonChaosDotBypassCarry, reportDamage: false));
        if (legacyChaosWhole > 0 && !player.Immune)
        {
            stats ??= CharacterPlayerStats(player);
            lifeTrap = ActorScale.Saturate((long)lifeTrap
                + DamagePlayerChaosOverTime(player, legacyChaosWhole, now, stats, null, reportDamage: false, allowHealing: false));
        }
        double mapChaosRate = MapChaosDegenPerSecond(player);
        double rawChaosRate = player.Degens.RawChaos + mapChaosRate;
        if (rawChaosRate > 0 && !player.Immune && incomingStat(Stat.BaseCannotBeDamaged) == 0)
        {
            stats ??= CharacterPlayerStats(player);
            int chaosLife = ApplyShiftedOverTimeDamageLocked(player, DamageType.Chaos, rawChaosRate * effectSeconds,
                recoveryFrom, now, stats, PlayerImmunities(player, stats), out _, out int rawChaosHealing,
                deferChaosHealing: healsChaos);
            chaosGroundDamage += rawChaosHealing;
            lifeTrap = ActorScale.Saturate((long)lifeTrap + chaosLife);
        }
        if (player.Degens.Physical > 0)
        {
            double physicalSeconds = DegenSeconds(GuardDamageOverTime(player, DamageType.Physical), lethe, recoveryFrom, now);
            double bloodRage = Math.Min(player.Degens.Physical, BloodRageDegen(player));
            double otherPhysical = Math.Max(0, player.Degens.Physical - bloodRage);
            double stepRate = TypedRate(DamageType.Physical, otherPhysical);
            if (bloodRage > 0)
            {
                stats ??= CharacterPlayerStats(player);
                double physFactor = 1 - Math.Clamp(PlayerDamageReduction(player, stats, hit: false).Physical,
                    0, DamageModel.DamageReductionCap) / 100d;
                double finalFactor = final * Math.Max(0, 1 + incomingStat(IncomingResourceDefences.UnhingedSaneDamageFinal) / 100d);
                stepRate += bloodRage * physFactor * BloodRageTakenFactor(player, stats, now, incomingStat) * finalFactor;
            }
            physicalTrapCarry += stepRate * physicalSeconds;
        }
        if (physicalTrapCarry != priorPhysicalTrapCarry)
            physicalTrapCarry = priorPhysicalTrapCarry + (physicalTrapCarry - priorPhysicalTrapCarry)
                * MonsterPrideTakenFactorLocked(player, now);
        double physicalDamage = Math.Max(0, physicalTrapCarry - priorPhysicalTrapCarry);
        stepDotDamage = elementalDamage + legacyChaosDamage + physicalDamage;
        int physicalWhole = Whole(ref physicalTrapCarry);
        if (physicalWhole > 0)
            lifeTrap = (int)Math.Min(int.MaxValue,
                (long)lifeTrap + DamagePlayerNonChaosOverTime(player, DamageType.Physical, physicalWhole, now, incomingStat));
        return lifeTrap;
    }

    internal static (bool DissolutionActive, int BurnLoss, int TrapLoss) ResolveRecoveryOverTimeLoss(
        Player player, int lifeBurn, int lifeTrap, double now,
        IReadOnlyDictionary<uint, int> recoveryStats, Func<uint, int> recoveryStat, ref uint lifeCap)
    {
        bool dissolutionActive = DissolutionOfTheFlesh.IsActive(recoveryStats);
        int burnLoss = dissolutionActive && lifeBurn > 0
            ? DissolutionOfTheFlesh.ApplyLifeDamage(player, lifeBurn, now, recoveryStat, leaveOneLife: true)
            : lifeBurn;
        int trapLoss = dissolutionActive && lifeTrap > 0 && !HardcoreProgressBlocked(player)
            ? PlayerDamageTaken.ApplyDissolutionLifeDamage(player, lifeTrap, now, recoveryStats)
            : lifeTrap;
        if (dissolutionActive && (lifeBurn > 0 || lifeTrap > 0))
            // ApplyLifeDamage already calculated the cap. LifeCap() also commits death and clears its reservation.
            lifeCap = (uint)player.PlayerLifeCap;
        RecordRechargeLifeDamage(player, Math.Max(burnLoss, trapLoss), now, recoveryStats);
        return (dissolutionActive, burnLoss, trapLoss);
    }

    static double MapChaosDegenPerSecond(Player player) =>
        MapModsOf(player) is { } chaosMap
            ? Math.Max(0, FxAreaPlayerStat(chaosMap, Stat.BaseChaosDamageTakenPerMinute, LeagueFor(player))) / 60d : 0;

    // Net ground/Blood Rage life degeneration against unspent excess recovery at the player's active life ceiling
    // (unreserved cap, Petrified Blood Low Life, or "cannot recover above X%"), so covered DoTs hold the ceiling
    // without 1-point client prediction flicker while never erasing damage above excess recovery.
    internal static bool ShouldNetRecoveryDotLoss(Player player, int recoveryCeilingPct, uint lifeCap,
        uint lifeBefore, uint afterBurn, uint lifeAfter, int lifeBurn, double tinctureLifeDrain, uint bladefallPayment,
        double nonFlaskLife, double oneShotLife, double flaskLife, double stepDotDamage, int trapLoss,
        bool dissolutionActive, bool hardcoreBlocked, bool cannotRecoverLife)
    {
        if (dissolutionActive || hardcoreBlocked || cannotRecoverLife
            || player.Degens.RawChaos != 0
            || MapChaosDegenPerSecond(player) > 0
            || trapLoss <= 0)
            return false;
        return UnusedLifeRecovery(player, recoveryCeilingPct, lifeCap, lifeBefore, afterBurn, lifeAfter, lifeBurn,
                tinctureLifeDrain, bladefallPayment, nonFlaskLife, oneShotLife, flaskLife) is (var excessContinuous, var excessTotal)
            && (stepDotDamage <= excessContinuous || trapLoss <= excessTotal);
    }

    static (uint Flask, uint NonFlask) LifeRecoveryCeilings(Player player, int recoveryCeilingPct, uint lifeCap)
    {
        uint? statCeiling = PetrifiedBlood.LifeCeiling(player, recoveryCeilingPct);
        uint flaskCeiling = statCeiling is uint sc ? Math.Min(lifeCap, sc) : lifeCap;
        return (flaskCeiling, Math.Min(flaskCeiling,
            player.PetrifiedBlood.Active ? PetrifiedBlood.LowLifeMaximum(player) : lifeCap));
    }

    // The step's recovery left unspent at the active life ceiling, continuous sources alone and with the one-shot
    // ones; null while Life is below the ceiling.
    static (double Continuous, double Total)? UnusedLifeRecovery(Player player, int recoveryCeilingPct, uint lifeCap,
        uint lifeBefore, uint afterBurn, uint lifeAfter, int lifeBurn, double tinctureLifeDrain, uint bladefallPayment,
        double nonFlaskLife, double oneShotLife, double flaskLife)
    {
        var (flaskCeiling, nonFlaskCeiling) = LifeRecoveryCeilings(player, recoveryCeilingPct, lifeCap);
        if (lifeAfter == nonFlaskCeiling && lifeBefore <= nonFlaskCeiling)
        {
            double spent = Math.Max(0L, (long)lifeAfter - lifeBefore) + lifeBurn + tinctureLifeDrain + bladefallPayment;
            return (Math.Max(0, nonFlaskLife - oneShotLife + flaskLife - spent), Math.Max(0, nonFlaskLife + flaskLife - spent));
        }
        if (lifeAfter == flaskCeiling && afterBurn <= flaskCeiling)
        {
            double flaskSpent = Math.Max(0L, (long)lifeAfter - afterBurn) + bladefallPayment;
            double excess = Math.Max(0, flaskLife - flaskSpent);
            return (excess, excess);
        }
        return null;
    }

    // Full Life under damage over time: the part of Righteous Fire's burn that the step's continuous non-flask
    // recovery, unspent at the life ceiling, already covers. Recovery that outpaces the burn keeps Life at the ceiling;
    // as for ground degeneration, the step's burn before rounding decides whether its whole points are covered.
    static int RecoveryCoveredBurn(Player player, int recoveryCeilingPct, uint lifeCap, uint lifeBefore,
        uint afterNonFlask, double continuousLife, int lifeBurn, double burnStep)
    {
        if (lifeBurn <= 0) return 0;
        uint ceiling = LifeRecoveryCeilings(player, recoveryCeilingPct, lifeCap).NonFlask;
        if (afterNonFlask != ceiling || lifeBefore > ceiling) return 0;
        double unused = Math.Max(0, continuousLife - ((long)afterNonFlask - lifeBefore));
        return unused > 0 && unused >= burnStep ? lifeBurn : (int)Math.Min(lifeBurn, Math.Floor(unused));
    }

    static void StartResourceRecovery(Player player, PlayerUpdatesState updates)
    {
        ResetDotRounding(player);
        // Unspent recovery at the life ceiling that the damaging ailments' Life loss may use, with under one point
        // carried between steps so a slow regeneration still covers a slow damage over time.
        var ailmentCover = new System.Runtime.CompilerServices.StrongBox<double>();
        double lifeCarry = 0, manaCarry = 0, burnCarry = 0, trapCarry = 0, physicalTrapCarry = 0, legacyChaosCarry = 0, elementalHealingCarry = 0, chaosHealingCarry = 0, flaskCarry = 0, last = updates.Schedule.Now(player);
        player.FlaskEffects.ResumeAt(last);
        double equipmentLifeLossCarry = 0;
        double? passiveVaalSoulCarry = null;
        double lifeRate = 0, esFromLifeRate = 0, manaRate = 0, burnPerSecond = 0, preventedPerSecond = 0, lifeRegenFactor = 1;
        double dotOnset = double.NegativeInfinity;
        double? corpseRecoveryDue = null;
        bool zealotsOath = false, convertLifeRegen = false, vaalPact = false, piousEsActive = false;
        bool recoverySampleMoving = false;
        bool cleanseCurses = false, cleanseAilments = false;
        double? periodicRegenStart = null, periodicShieldRegenStart = null, periodicCleanseStart = null;
        double? defenceRegenStart = null;
        double? masteryRecoveryStart = null;
        int masteryRecoveryDivisor = 0;
        double periodicLifePerSecond = 0, periodicEsPerSecond = 0, periodicShieldRegenPerEvasion = 0, piousScaledFactor = 0, piousWardBreakFactor = 0;
        double defenceRegenLifeFactor = 0, defenceRegenEsFactor = 0;
        IReadOnlyDictionary<uint, int> recoveryStats = System.Collections.Frozen.FrozenDictionary<uint, int>.Empty;
        Func<uint, int> RecoveryStat = key => recoveryStats.GetValueOrDefault(key);
        (long Flat, long Percent) timedLifeRegeneration = default;
        int MasteryBaselineStat(uint key) => key switch
        {
            Stat.BaseLifeRegenerationRatePerMinute => ActorScale.Saturate((long)RecoveryStat(key) - timedLifeRegeneration.Flat),
            Stat.LifeRegenerationRatePerMinutePct => ActorScale.Saturate((long)RecoveryStat(key) - timedLifeRegeneration.Percent),
            _ => RecoveryStat(key),
        };
        var cachedRf = player.RighteousFire;
        double cachedSelfBurn = 0;
        var rates = RecoveryRates.GetOrCreateValue(updates);
        EveryFrameAsPlayer(player, () => PlayerUpdatesCurrent(player, updates), async player =>
        {
            AdvanceUtilityFlasks(player, updates);
            await AdvanceMonsterFlaskDrain(player, updates.Schedule.Now(player));
            await PublishFlaskChanges(player);
            if (!PlayerUpdatesCurrent(player, updates)) return;
            if (ConsumePendingFlaskVaalSouls(player))
            {
                await SendVaalSouls(player);
                if (!PlayerUpdatesCurrent(player, updates)) return;
            }
            await EndGracePeriod(player);
            if (!PlayerUpdatesCurrent(player, updates)) return;
            RighteousFireState? rf = null;
            uint lifeBefore, lifeAfter, manaBefore, manaAfter, manaCap;
            bool dead, instantLifeChanged, instantManaChanged, trapDeath = false;
            List<Flasks.Effect> ended;
            double now;
            int? ailmentDeathEpoch = null;
            bool pbDeath = false, pbRateChanged = false, pbRateBlocked = false, predictedRecoveryChanged = false;
            // What moved Life this step: a source or a loss the client does not predict, new rates, and whether anything else
            // already marked the life this frame (a hit before the step).
            bool lifeUnpredicted = false, lifeLost = false, ratesRead = false, lifeMarkedBefore = false;
            // Life as the regeneration left it; what the rest of the step does to Life (ailments and the like) is a loss or
            // a source the client does not predict, so a different Life at the end of the step is sent.
            uint lifeCommitted = 0;
            bool pulseCleanseCurses = false;
            List<uint>? deactivatedTinctures = null;
            // Whether the client may predict this step's Life (decided under the gate, applied once the listeners ran).
            bool predictLife = false;
            // The step's death, under the gate, once its Life is 0: tinctures off, the lethal epoch, the step's carries
            // reset.
            void DieInStepLocked()
            {
                DeactivateAllTincturesOnDeathLocked(player, now, recoveryStats, ref deactivatedTinctures);
                ailmentDeathEpoch = player.IncomingHitEpoch; dead = true;
                equipmentLifeLossCarry = 0;
                ResetDotRounding(player);
                lifeCarry = manaCarry = burnCarry = trapCarry = physicalTrapCarry = legacyChaosCarry =
                    elementalHealingCarry = chaosHealingCarry = flaskCarry = 0;
                manaAfter = manaBefore;
            }
            // The step's recovery reports are held while its pool writes go on and raised once the projectile gate is
            // released (as a flask use raises them after the flask-bar gate): a listener's change to a pool is kept,
            // never overwritten by a later write from an earlier snapshot, and a listener may take the gate itself.
            var stepMutation = ProjectileMutation(player);
            var recoveryReports = RecoveryReport.Defer();
            try
            {
                // Commit earlier projectile hits before advancing leech/recovery to this resource boundary.
                now = updates.Schedule.ResourceNow(player);
                if (!PlayerUpdatesCurrent(player, updates)) return;
                rf = player.RighteousFire;
                var fireSkill = rf is null ? null : CurrentRighteousFireSkillLocked(player, rf);
                if (rf is not null && fireSkill is null)
                {
                    if (PlanRighteousFireDetachLocked(player, rf) is { } stale)
                        QueueRighteousFireCleanupLocked(player, stale, "Righteous Fire source became invalid at resource commit");
                    rf = null;
                }
                if (player.LeavingArea)
                {
                    // A failed transfer can resume this connection. Do not catch up old cached rates through loading.
                    // These sessions accrue independently of 'last'; settle and discard their loading-time recovery.
                    DiscardLoadingRecovery(player, now);
                    passiveVaalSoulCarry = null;
                    player.UtilityFlaskEffects.ForgetManaRestrictionsThrough(now);
                    periodicRegenStart = periodicShieldRegenStart = periodicCleanseStart = null;
                    masteryRecoveryStart = defenceRegenStart = null;
                    corpseRecoveryDue = null;
                    equipmentLifeLossCarry = 0;
                    last = now;
                    rates.Stale = true;
                    return;
                }
                double seconds = now - last;
                if (seconds <= 0) return;
                // The rates are read again when the stats changed (PlayerStatsUpdated: a moving or life condition too) or
                // Righteous Fire started or ended, not every step.
                double selfBurn = rf is null ? 0 : RighteousFireBaseDps(player, rf, fireSkill!.Stats, self: true);
                if (rates.Stale || rf != cachedRf || cachedSelfBurn != selfBurn)
                {
                    using var statScope = new PlayerStatScope(player);
                    rates.Stale = false; ratesRead = true;
                    recoveryStats = CachedPlayerStatsReadOnly(player, out lifeRate, out esFromLifeRate,
                        out timedLifeRegeneration);
                    recoverySampleMoving = player.Walk.Moving(AreaTime(player));
                    manaRate = PanelStats.ManaPerMinute(
                        PanelStats.WhileMoving(RecoveryStat, recoverySampleMoving), player.Pools.Mana) / 60;
                    player.PetrifiedBlood.RefreshThreshold(LowLifeThresholdPct(recoveryStats));
                    preventedPerSecond = PreventedDamageRecovery.PerSecond(
                        PanelStats.WhileMoving(RecoveryStat, player.Walk.Moving(AreaTime(player))));
                    lifeRegenFactor = LifeRegenerationKeystoneFactor(RecoveryStat);
                    zealotsOath = PanelStats.ZealotsOath(RecoveryStat);
                    if (zealotsOath) lifeRate = 0;
                    masteryRecoveryDivisor = RecoveryStat(Stat.Recover1LifePerXLifeRegenerationPerMinuteEvery4Seconds);
                    masteryRecoveryStart = masteryRecoveryDivisor > 0 && player.PlayerLife > 0
                        ? masteryRecoveryStart ?? now : null;
                    bool lifeBlocked = PanelStats.LifeRegenerationBlocked(RecoveryStat);
                    bool esAllowed = EnergyShield.ConversionAllowed(RecoveryStat);
                    convertLifeRegen = zealotsOath && esAllowed && !lifeBlocked;
                    // The influenced body armour suffix: its id says ten seconds, its text "Every 4 seconds".
                    int periodic = RecoveryStat(Stat.VirtualGainLifeRegenerationPerMinutePctFor1SecondEvery4Seconds)
                        + RecoveryStat(Stat.GuardianGainLifeRegenerationPerMinutePctFor1SecondEvery10Seconds);
                    periodicRegenStart = periodic > 0 && player.PlayerLife > 0
                        ? periodicRegenStart ?? now : null;
                    cleanseAilments = RecoveryStat(Stat.GuardianRemoveCursesAndStatusAilmentsEvery10Seconds) > 0
                        || RecoveryStat(Stat.GuardianEvery4SecondsRemoveElementalAilmentsOnYou) > 0;
                    cleanseCurses = RecoveryStat(Stat.GuardianRemoveCursesAndStatusAilmentsEvery10Seconds) > 0
                        || RecoveryStat(Stat.GuardianEvery4SecondsRemoveCursesOnYou) > 0;
                    periodicCleanseStart = (cleanseCurses || cleanseAilments) && player.PlayerLife > 0 ? periodicCleanseStart ?? now : null;
                    if (periodic > 0 && !lifeBlocked)
                    {
                        if (zealotsOath)
                        {
                            periodicLifePerSecond = 0;
                            periodicEsPerSecond = convertLifeRegen
                                ? player.Pools.EnergyShield * (double)periodic / 6000 * EnergyShield.RegenerationMultiplier(RecoveryStat)
                                : 0;
                        }
                        else
                        {
                            double periodicBeforeRecovery = player.PlayerMaxLife * (double)periodic / 6000
                                * Math.Max(0, 1 + RecoveryStat(Stat.LifeRegenerationRatePlusPct) / 100.0) * lifeRegenFactor;
                            periodicLifePerSecond = periodicBeforeRecovery
                                * Math.Max(0, 1 + RecoveryStat(Stat.LifeRecoveryRatePlusPct) / 100.0)
                                * PanelStats.MapRecoveryMultiplier(RecoveryStat)
                                * PanelStats.FinalRecoverySpeedMultiplier(RecoveryStat, Stat.LifeRecoverySpeedPlusPctFinalFromMap);
                            if (esAllowed)
                            {
                                int sharePct = RecoveryStat(Stat.XPctLifeRegenerationAppliesToEnergyShield);
                                double shareRate = sharePct > 0
                                    ? player.Pools.EnergyShield * (periodic * Math.Min(sharePct, 100) / 100.0) / 6000 * EnergyShield.RegenerationMultiplier(RecoveryStat)
                                    : 0;
                                double piousRate = PanelStats.PiousPathActive(RecoveryStat)
                                    ? periodicBeforeRecovery * Math.Max(0, 1 + RecoveryStat(Stat.EnergyShieldRecoveryRatePlusPct) / 100.0)
                                        * PanelStats.MapRecoveryMultiplier(RecoveryStat)
                                        * PanelStats.FinalRecoverySpeedMultiplier(RecoveryStat, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap)
                                    : 0;
                                periodicEsPerSecond = shareRate + piousRate;
                            }
                            else periodicEsPerSecond = 0;
                        }
                    }
                    else
                    {
                        periodicLifePerSecond = 0;
                        periodicEsPerSecond = 0;
                    }
                    int shieldFromEvasion = RecoveryStat(Stat.RegenerateEnergyShieldEqualToPctEvasionRatingOver1SecondEvery4Seconds);
                    periodicShieldRegenStart = shieldFromEvasion > 0 && player.PlayerLife > 0
                        ? periodicShieldRegenStart ?? now : null;
                    periodicShieldRegenPerEvasion = esAllowed
                        ? Math.Max(0, shieldFromEvasion) / 100d * EnergyShield.RegenerationMultiplier(RecoveryStat)
                        : 0;
                    // Armour and Evasion Mastery: "Every 4 seconds, Regenerate Life equal to 1% of Armour and Evasion
                    // Rating over 1 second". Regeneration, so the Life regeneration modifiers, Zealot's Oath, Pious Path,
                    // and life-to-ES regeneration sharing apply.
                    int defenceRegenPct = RecoveryStat(Stat.Every4SecondsRegeneratePctOfArmourAndEvasionAsLifeOver1Second);
                    defenceRegenStart = defenceRegenPct > 0 && player.PlayerLife > 0 ? defenceRegenStart ?? now : null;
                    defenceRegenLifeFactor = defenceRegenPct > 0 && !zealotsOath && !lifeBlocked
                        ? defenceRegenPct / 100d * PanelStats.LifeRegenerationMultiplier(RecoveryStat) * lifeRegenFactor : 0;
                    if (defenceRegenPct > 0 && !lifeBlocked && esAllowed)
                    {
                        double baseFactor = defenceRegenPct / 100d;
                        if (convertLifeRegen)
                            defenceRegenEsFactor = baseFactor * EnergyShield.RegenerationMultiplier(RecoveryStat);
                        else if (!zealotsOath)
                        {
                            double esFactor = 0;
                            if (PanelStats.PiousPathActive(RecoveryStat))
                                esFactor += baseFactor * Math.Max(0, 1 + RecoveryStat(Stat.LifeRegenerationRatePlusPct) / 100.0)
                                    * lifeRegenFactor * Math.Max(0, 1 + RecoveryStat(Stat.EnergyShieldRecoveryRatePlusPct) / 100.0)
                                    * PanelStats.MapRecoveryMultiplier(RecoveryStat)
                                    * PanelStats.FinalRecoverySpeedMultiplier(RecoveryStat, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap);
                            if (RecoveryStat(Stat.XPctLifeRegenerationAppliesToEnergyShield) is > 0 and var share)
                                esFactor += baseFactor * Math.Min(share, 100) / 100d * EnergyShield.RegenerationMultiplier(RecoveryStat);
                            defenceRegenEsFactor = esFactor;
                        }
                        else defenceRegenEsFactor = 0;
                    }
                    else defenceRegenEsFactor = 0;
                    if (!zealotsOath && PanelStats.PiousPathActive(RecoveryStat) && !lifeBlocked && esAllowed)
                    {
                        double esRec = Math.Max(0, 1 + RecoveryStat(Stat.EnergyShieldRecoveryRatePlusPct) / 100.0);
                        double lifeRec = Math.Max(0, 1 + RecoveryStat(Stat.LifeRecoveryRatePlusPct) / 100.0);
                        piousEsActive = true;
                        piousWardBreakFactor = lifeRegenFactor
                            * Math.Max(0, 1 + RecoveryStat(Stat.LifeRegenerationRatePlusPct) / 100.0)
                            * esRec
                            * PanelStats.MapRecoveryMultiplier(RecoveryStat)
                            * PanelStats.FinalRecoverySpeedMultiplier(RecoveryStat, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap);
                        piousScaledFactor = lifeRec > 0 ? lifeRegenFactor * esRec / lifeRec : 0;
                    }
                    else
                    {
                        piousEsActive = false;
                        piousWardBreakFactor = 0;
                        piousScaledFactor = 0;
                    }
                    vaalPact = RecoveryStat(Stat.KeystoneVaalPact) != 0;
                    burnPerSecond = rf is null ? 0 : DamageModel.Mitigate(selfBurn
                        * Math.Max(0, 1 + RecoveryStat(Stat.BuffEffectOnSelfPlusPct) / 100d),
                        Resistance(player, DamageType.Fire), MaxResistance(player, DamageType.Fire));
                    cachedRf = rf;
                    cachedSelfBurn = selfBurn;
                }
                double recoveryFrom = last;
                passiveVaalSoulCarry = AdvancePassiveVaalSoulsLocked(player, recoveryFrom, now, recoveryStats, passiveVaalSoulCarry);
                bool lifeFlaskActive = player.FlaskEffects.AnyLife;
                double life, mana;
                bool trackManaWaiver = player.BladefallTrarthus is { Ended: false, PaysLife: false };
                var manaRestrictions = player.UtilityFlaskEffects;
                (life, mana, ended) = AdvanceFlaskRecovery(player, last, now, trackManaWaiver, out double waivedManaSeconds,
                    out double flaskRecovered, RecoveryStat, manaRestrictions.TracksManaRecoveryRestrictions ? manaRestrictions : null,
                    RecoveryStat(Stat.ChaosDamagePerMinuteWhileAffectedByFlask));
                last = now;
                lifeBefore = player.PlayerLife; lifeMarkedBefore = player.Frames.Area?.Life.LifeChanged(player) ?? true;
                manaBefore = player.PlayerMana;
                manaCap = (uint)UnreservedMana(player);
                var leech = LeechOf(player);
                instantLifeChanged = leech.InstantLifeChanged;
                instantManaChanged = leech.InstantManaChanged;
                leech.InstantLifeChanged = leech.InstantManaChanged = false;
                dead = lifeBefore == 0;
                if (dead)
                {
                    DissolutionOfTheFlesh.Reset(player);
                    AdvanceTincturesLocked(player, now, seconds, recoveryStats, out _, out _, ref deactivatedTinctures);
                    ClearPlayerDecay(player);
                    ClearUtilityFlaskDamage(player, now);
                    ClearCorruptedBlood(player);
                    ClearEssenceAuraExposure(player);
                    ResetDotRounding(player);
                    lifeCarry = manaCarry = burnCarry = trapCarry = physicalTrapCarry = legacyChaosCarry =
                            elementalHealingCarry = chaosHealingCarry = flaskCarry = 0;
                    player.NonChaosDotBypassCarry = player.NonChaosDotTakenCarry = player.NonChaosDotManaCarry =
                        player.ChaosDotBypassCarry = player.ChaosDotManaCarry = 0;
                    FortificationOf(player).Clear();
                    leech.Clear(now);
                    player.LifeRecoup.Clear();
                    SiphonRegenerationByPlayer.Remove(player);
                    ScheduleSiphonPulse(player, null);
                    ShieldRecoup.Remove(player);
                    PreventedDamageOf(player).Clear();
                    ClearDivineShield(player);
                    ClearGhostDance(player);
                    ClearDefiance(player);
                    player.EnergyShield.Empty();
                    KeystoneRecovery.Remove(player);
                    PeriodicRetaliations.Remove(player);
                    CruelRetortUses.Remove(player);
                    ClearEverlastingSacrifice(player);
                    ClearWardBreakOnDeath(player);
                    ClearFlaskMovementImmunity(player);
                    player.LastStunnedOrBlockedStunAt = double.NegativeInfinity;
                    player.LastStoppedTakingDotAt = double.NegativeInfinity;
                    player.TakingDotLastTick = false;
                    player.LastStoppedTakingFireAt = player.NoBurningDamageUntil = player.TakingHazardFireUntil = double.NegativeInfinity;
                    player.TakingFireLastTick = false;
                    dotOnset = double.NegativeInfinity;
                    player.LastCritTakenAt = double.NegativeInfinity;
                    player.StationarySince = double.NegativeInfinity;
                    periodicRegenStart = periodicShieldRegenStart = periodicCleanseStart = null;
                    masteryRecoveryStart = defenceRegenStart = null;
                    corpseRecoveryDue = null;
                    equipmentLifeLossCarry = 0;
                    lifeAfter = lifeBefore;
                    manaAfter = manaBefore;
                }
                else
                {
                    TickPeriodicRetaliationLocked(player, now, RecoveryStat);
                    if (DissolutionOfTheFlesh.Step(player, now, recoveryStats)) lifeUnpredicted = true;
                    uint lifeCap = LifeCap(player);
                    double corpseRecovery = 0;
                    if (RecoveryStat(Stat.ConsumeNearbyCorpseEvery3SecondsToRecoverPctMaximumLife) > 0 && !InTown(player))
                    {
                        corpseRecoveryDue ??= now + 3;
                        if (now >= corpseRecoveryDue.Value)
                        {
                            double elapsedIntervals = 1 + Math.Floor((now - corpseRecoveryDue.Value) / 3);
                            corpseRecoveryDue += elapsedIntervals * 3;
                            corpseRecovery = RecoveryMasteryConsumeNearbyCorpseLocked(player, now, RecoveryStat);
                            if (player.PlayerLife != lifeBefore)
                            {
                                lifeBefore = player.PlayerLife;
                                lifeUnpredicted = true;
                            }
                            if (leech.InstantLifeChanged)
                            {
                                instantLifeChanged = true;
                                leech.InstantLifeChanged = false;
                            }
                        }
                    }
                    else corpseRecoveryDue = null;
                    var leeched = TakeLeechRecovery(player, now, lifeBefore >= lifeCap, manaBefore >= manaCap,
                        player.EnergyShield.Current >= player.EnergyShield.Maximum);
                    double mapRecovery = PanelStats.MapRecoveryMultiplier(RecoveryStat);
                    bool noRegeneration = RecoveryStat(Stat.MapPlayersNoRegenerationIncludingEs) != 0;
                    life *= mapRecovery;
                    var itemAuras = NearbyItemRegeneration(player, player.Walk.Position(now), now, playerReceiver: true);
                    double ItemLifeRate(int percent, Func<uint, int> get) => percent == 0 ? 0
                        : player.PlayerMaxLife * (double)percent / 6000
                            * PanelStats.LifeRegenerationMultiplier(get) * lifeRegenFactor;
                    double itemLifeRegen = ItemLifeRate(itemAuras.LifePerMinutePct, RecoveryStat) * seconds;
                    double manaRecovery = manaRate * seconds;
                    bool manaDependsOnMoving = RecoveryStat(Stat.ManaRegenerationRatePlusPctWhileMoving) != 0
                        || RecoveryStat(Stat.ManaRegenerationRatePlusPctWhileStationary) != 0;
                    double extraManaMoving = manaDependsOnMoving
                        ? player.Walk.MovingSeconds(recoveryFrom, now) - (recoverySampleMoving ? seconds : 0) : 0;
                    double ManaPerSecond(bool moving)
                    {
                        var recovery = PanelStats.WhileMoving(RecoveryStat, moving);
                        int ManaWithAura(uint stat) => stat == Stat.ManaRegenerationRatePlusPct
                            ? ActorScale.Saturate((long)recovery(stat) + itemAuras.ManaRatePct) : recovery(stat);
                        return PanelStats.ManaPerMinute(ManaWithAura, player.Pools.Mana) / 60;
                    }
                    if (itemAuras.ManaRatePct != 0) manaRecovery = ManaPerSecond(recoverySampleMoving) * seconds;
                    if (extraManaMoving != 0 && manaDependsOnMoving)
                        manaRecovery += (ManaPerSecond(true) - ManaPerSecond(false)) * extraManaMoving;
                    double finalTakenFactor = RecoveryStat(Stat.BaseCannotBeDamaged) > 0 ? 0
                        : PlayerFinalOverTimeTakenFactor(player, RecoveryStat, lifeFlaskActive);
                    double takenFactor = finalTakenFactor
                        * Math.Max(0, 1 + (RecoveryStat(Stat.BaseDamageTakenPlusPct)
                            + RecoveryStat(Stat.DegenEffectPlusPct)) / 100.0);
                    bool movingNow = player.Walk.Moving(now);
                    double lifeRecovery = lifeRate * seconds, shieldRecovery = esFromLifeRate * seconds;
                    bool lifeDependsOnMoving = RecoveryStat(Stat.LifeRegenerationPerMinuteWhileMoving) != 0
                        || RecoveryStat(Stat.LifeRegenerationRatePerMinutePctWhileMoving) != 0
                        || RecoveryStat(Stat.LifeRegenerationRatePerMinutePctWhileStationary) != 0;
                    double extraMoving = lifeDependsOnMoving
                        ? player.Walk.MovingSeconds(recoveryFrom, now) - (recoverySampleMoving ? seconds : 0) : 0;
                    if (extraMoving != 0)
                    {
                        var moved = PanelStats.LifeRegeneration(PanelStats.WhileMoving(RecoveryStat, true),
                            player.Pools.Life, player.Pools.EnergyShield, lifeRegenFactor);
                        var still = PanelStats.LifeRegeneration(PanelStats.WhileMoving(RecoveryStat, false),
                            player.Pools.Life, player.Pools.EnergyShield, lifeRegenFactor);
                        lifeRecovery += (moved.Life - still.Life) * extraMoving / 60;
                        shieldRecovery += (moved.EnergyShield - still.EnergyShield) * extraMoving / 60;
                    }
                    if (movingNow) player.StationarySince = double.NegativeInfinity;
                    else if (!double.IsFinite(player.StationarySince)) player.StationarySince = now;
                    else player.StationarySince = Math.Max(player.StationarySince, player.Walk.LastDisplacementAt);
                    bool takingDotNow = HasHostileSiphon(player, now) || player.TrapDegenPerSecond > 0 || burnPerSecond > 0
                        || MapChaosDegenPerSecond(player) > 0
                        || player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now) > 0
                        || player.IncomingAilments.Bleeding(now)
                        || player.IncomingAilments.PoisonStacks(now) > 0
                        || player.ResourceEffectsState is ResourceEffectsState { Temptation.Active: true }
                        || CorruptedBloodStacks(player, now) > 0;
                    if (player.TakingDotLastTick && !takingDotNow)
                    {
                        player.LastStoppedTakingDotAt = now;
                        if (RecoveryStat(Stat.LifeAndEnergyShieldRecoveryRatePlusPctIfStoppedTakingDamageOverTimeRecently) != 0)
                        {
                            rates.Stale = true;
                            MarkPlayerStats(player, PlayerStatStep.Recovery);
                        }
                    }
                    if (takingDotNow && !player.TakingDotLastTick) dotOnset = recoveryFrom;
                    player.TakingDotLastTick = takingDotNow;
                    bool healsElemental = ConvertsElementalDamageToHealing(DamageType.Fire, RecoveryStat);
                    bool canTakeFire = !player.Immune && !InGracePeriod(player) && RecoveryStat(Stat.BaseCannotBeDamaged) == 0
                        && !PlayerImmunities(player, recoveryStats).Contains(DamageType.Fire) && !healsElemental;
                    bool takingFireNow = canTakeFire && (burnPerSecond > 0 || TakesFireOverTime(player, now, RecoveryStat));
                    if (player.TakingFireLastTick && !takingFireNow) player.LastStoppedTakingFireAt = now;
                    player.NoBurningDamageUntil =
                        RecoveryStat(Stat.TakeNoFireDamageOverTimeIfStoppedTakingFireDamageOverTimeRecently) != 0
                            ? player.LastStoppedTakingFireAt + RecentEvents.WindowSeconds : double.NegativeInfinity;
                    // Fire that takes nothing is not burning damage taken: its end starts no new four seconds.
                    player.TakingFireLastTick = takingFireNow && now >= player.NoBurningDamageUntil;
                    var lethe = takingDotNow && now < dotOnset + 1 + seconds && RecoveryStat(Stat.KeystoneLetheShade) != 0
                        ? new DamageTakenWindow(dotOnset, dotOnset + 1, .5) : default;
                    double unhingedFinal = Math.Max(0, 1 + RecoveryStat(IncomingResourceDefences.UnhingedSaneDamageFinal) / 100.0);
                    double trapTakenFactor = takenFactor * unhingedFinal;
                    var burnWindow = burnPerSecond > 0 ? GuardDamageOverTime(player, DamageType.Fire) : default;
                    // The ground's elements share a window; what its Fire part takes less is worked out there.
                    var elementalWindow = player.Degens.Elemental > 0 ? GuardDamageOverTime(player, DamageType.Cold) : default;
                    int burnTakenPct = ActorScale.Saturate((long)RecoveryStat(Stat.BaseDamageTakenPlusPct)
                        + RecoveryStat(Stat.DegenEffectPlusPct));
                    double burnStep = (InGracePeriod(player) ? 0 : burnPerSecond * PlayerAilmentDamageTakenFactor(player, now, burnTakenPct))
                        * DegenSeconds(burnWindow, lethe, recoveryFrom, now) * finalTakenFactor;
                    burnCarry += burnStep;
                    int burnWhole = (int)Math.Truncate(burnCarry); burnCarry -= burnWhole;
                    int lifeBurn = healsElemental ? 0 : DamagePlayerNonChaosOverTime(player, DamageType.Fire, burnWhole, now, RecoveryStat);
                    int lifeTrap = ApplyGroundDegenOverTime(player, recoveryFrom, now, seconds, trapTakenFactor,
                        elementalWindow, healsElemental, RecoveryStat, ref trapCarry, ref physicalTrapCarry, ref legacyChaosCarry,
                        out double elementalGroundDamage, out double chaosGroundDamage, out double stepDotDamage,
                        recoveryStats, lethe, finalTakenFactor);
                    lifeTrap = ActorScale.Saturate((long)lifeTrap + StepHostileSiphonLocked(player,
                        recoveryFrom, now, recoveryStats, lethe, ActorScale.Saturate((long)lifeBurn + lifeTrap),
                        out int siphonDamage, out int siphonHealing));
                    stepDotDamage += siphonDamage;
                    chaosGroundDamage += siphonHealing;
                    var (dissolutionActive, _, trapLoss) = ResolveRecoveryOverTimeLoss(
                        player, lifeBurn, lifeTrap, now, recoveryStats, RecoveryStat, ref lifeCap);
                    double lifeRecharge = AdvanceKeystoneRecovery(player, recoveryFrom, now, lifeBefore < lifeCap, RecoveryStat);
                    int recoveryCeilingPct = PetrifiedBlood.RecoveryCeilingPct(RecoveryStat);
                    uint esCeiling = EnergyShieldCapForKeystones(player,
                        EnergyShieldRecoveryCeiling(player, recoveryCeilingPct), recoveryStats);
                    player.EnergyShield.Advance(recoveryFrom, now, RecoveryStat, true, esCeiling);
                    AdvanceGhostDanceLocked(player, now, RecoveryStat);
                    AdvanceDefianceLocked(player, now);
                    double divineShieldEs = TakeDivineShieldPreventedLocked(player, recoveryFrom, now, RecoveryStat);
                    double periodicWindow = periodicRegenStart is double start
                        ? PeriodicRegenSeconds(now - start) - PeriodicRegenSeconds(recoveryFrom - start) : 0;
                    if (periodicCleanseStart is double cleanseStart && now - cleanseStart >= 4
                        && Math.Floor((now - cleanseStart) / 4) > Math.Floor((recoveryFrom - cleanseStart) / 4))
                    {
                        pulseCleanseCurses = cleanseCurses;
                        if (cleanseAilments) CleanseTimeOfNeedElementalAilmentsLocked(player, now);
                    }
                    var fortification = FortificationOf(player);
                    double fortificationTime = AreaTime(player);
                    if (fortification.RegenPerStack != 0) EvaluateFortificationLocked(player, fortificationTime);
                    var prevented = PreventedDamageOf(player);
                    double masteryRecovery = 0;
                    if (masteryRecoveryStart is double pulseStart && !vaalPact && !zealotsOath
                        && !PanelStats.LifeRegenerationBlocked(RecoveryStat))
                    {
                        long pulse = NextRecoveryMasteryPulse(pulseStart, recoveryFrom);
                        for (double pulseAt = RecoveryMasteryPulseAt(pulseStart, pulse); pulseAt <= now;
                            pulseAt = RecoveryMasteryPulseAt(pulseStart, ++pulse))
                        {
                            // The snapshot includes the panel's timed additions. Sample each source only at the pulse.
                            var moving = PanelStats.WhileMoving(MasteryBaselineStat, player.Walk.Moving(pulseAt));
                            double rate = PanelStats.LifeRegeneration(moving, player.Pools.Life, player.Pools.EnergyShield,
                                lifeRegenFactor).Life / 60
                                + ItemLifeRate(NearbyItemRegeneration(player, player.Walk.Position(pulseAt), pulseAt,
                                    playerReceiver: true).LifePerMinutePct, moving)
                                + SiphonLifeRegenerationRate(player, pulseStart, pulse, pulseAt, moving, lifeRegenFactor)
                                + (fortification.RecoveryRateAt(pulseAt) + player.WardBreak.RecoveryPerSecond(pulseAt)
                                        * PanelStats.LifeRegenerationMultiplier(moving)
                                    + player.Unhinged.HitRecovery.Rate(pulseAt) + player.HitRegenRecovery.Rate(pulseAt)
                                    + (player.CastRegenRecovery?.Rate(pulseAt) ?? 0) + (player.BlockRegenRecovery?.Rate(pulseAt) ?? 0)
                                    + (player.SavageRegenRecovery?.Rate(pulseAt) ?? 0)
                                    + prevented.Rate(pulseAt, PreventedDamageRecovery.PerSecond(moving))) * lifeRegenFactor;
                            if (periodicRegenStart is double periodicStart && pulseAt - periodicStart >= 4
                                && (pulseAt - periodicStart) % 4 < 1)
                                rate += periodicLifePerSecond;
                            if (defenceRegenStart is double defenceStartAtPulse && pulseAt - defenceStartAtPulse >= 4
                                && (pulseAt - defenceStartAtPulse) % 4 < 1)
                                rate += ((double)player.Pools.ArmourAt(player.Walk.Moving(pulseAt))
                                    + PlayerEvasion(player, recoveryStats)) * defenceRegenLifeFactor;
                            masteryRecovery += Math.Floor(Math.Max(0, rate) * 60 / masteryRecoveryDivisor);
                        }
                        ScheduleSiphonPulse(player, pulseStart, pulse);
                    }
                    else ScheduleSiphonPulse(player, null);
                    double periodicLife = periodicLifePerSecond * periodicWindow;
                    var siphon = TakeSiphonRegenerationLocked(player, RecoveryStat, lifeRegenFactor);
                    double periodicEs = periodicEsPerSecond * periodicWindow + siphon.EnergyShield;
                    double periodicShieldSeconds = periodicShieldRegenStart is double shieldStart
                        ? PeriodicRegenSeconds(now - shieldStart) - PeriodicRegenSeconds(recoveryFrom - shieldStart) : 0;
                    double periodicShield = periodicShieldSeconds > 0 && periodicShieldRegenPerEvasion > 0
                        ? PlayerEvasion(player, recoveryStats) * periodicShieldRegenPerEvasion * periodicShieldSeconds : 0;
                    double defenceRegenSeconds = defenceRegenStart is double defenceStart
                        ? PeriodicRegenSeconds(now - defenceStart) - PeriodicRegenSeconds(recoveryFrom - defenceStart) : 0;
                    double defenceRegenBase = 0;
                    if (defenceRegenSeconds > 0)
                    {
                        int armour = player.Pools.ArmourAt(movingNow), evasion = PlayerEvasion(player, recoveryStats);
                        defenceRegenBase = ((double)armour + evasion) * defenceRegenSeconds;
                        if (Quantities.HasOverrides)
                            defenceRegenBase = Quantities.OfDouble("armour_evasion_periodic_regen_base",
                                defenceRegenBase, ArmourEvasionRegenInputs, [armour, evasion, defenceRegenSeconds], LeagueFor(player));
                    }
                    double defenceRegenLife = defenceRegenBase * defenceRegenLifeFactor;
                    if (defenceRegenBase > 0 && defenceRegenEsFactor > 0)
                        player.EnergyShield.Gain([("regen", defenceRegenBase * defenceRegenEsFactor)], esCeiling);
                    double itemEsRegen = convertLifeRegen
                        ? player.Pools.EnergyShield * (double)itemAuras.LifePerMinutePct / 6000
                            * EnergyShield.RegenerationMultiplier(RecoveryStat) * seconds
                        : piousEsActive ? itemLifeRegen * piousScaledFactor : 0;
                    var (zerphiLife, coruscatingEs) = AdvanceUniqueFlaskOverTimeRecovery(player, recoveryFrom, now, RecoveryStat);
                    // One gain, reported per source: leech, regeneration, and a flask's recovery over time.
                    player.EnergyShield.Gain([("leech", leeched.EnergyShield),
                        ("regen", shieldRecovery + periodicEs + periodicShield + divineShieldEs + itemEsRegen),
                        ("flask", coruscatingEs)], esCeiling);
                    double fortificationLife = fortification.TakeRecovery(fortificationTime, now);
                    int expiredFortification = SettleFortificationLossLocked(player, fortification, fortificationTime, RecoveryStat);
                    if (convertLifeRegen) player.EnergyShield.Gain([("regen", fortificationLife)], esCeiling);
                    var (wardBreakLifeRaw, stunEnergyShield) = player.WardBreak.TakeLifeAndEnergyShieldRecovery(now);
                    if (stunEnergyShield > 0)
                        player.EnergyShield.Gain([("regen",
                            stunEnergyShield * EnergyShield.RegenerationMultiplier(RecoveryStat))], esCeiling);
                    if (convertLifeRegen)
                        player.EnergyShield.Gain([("regen",
                            wardBreakLifeRaw * EnergyShield.RegenerationMultiplier(RecoveryStat))], esCeiling);
                    double timedRegenLife = player.Unhinged.HitRecovery.Take(now) + player.HitRegenRecovery.Take(now)
                        + (player.CastRegenRecovery?.Take(now) ?? 0) + (player.BlockRegenRecovery?.Take(now) ?? 0)
                        + (player.SavageRegenRecovery?.Take(now) ?? 0);
                    if (noRegeneration) timedRegenLife = 0;
                    double preventedLife = PreventedDamageOf(player).Take(recoveryFrom, now, preventedPerSecond);
                    if (convertLifeRegen) player.EnergyShield.Gain([("regen", preventedLife)], esCeiling);
                    if (convertLifeRegen) player.EnergyShield.Gain([("regen", timedRegenLife)], esCeiling);
                    if (piousEsActive)
                        player.EnergyShield.Gain([("regen",
                            (fortificationLife + preventedLife + timedRegenLife) * piousScaledFactor
                            + wardBreakLifeRaw * piousWardBreakFactor)], esCeiling);
                    double wardBreakLife = wardBreakLifeRaw * PanelStats.LifeRegenerationMultiplier(RecoveryStat);
                    double recoupLife = player.LifeRecoup.Take(now) * mapRecovery
                        * PanelStats.FinalRecoverySpeedMultiplier(RecoveryStat, Stat.LifeRecoverySpeedPlusPctFinalFromMap);
                    AdvanceShieldRecoupLocked(player, now, RecoveryStat, mapRecovery, esCeiling);
                    // Flask recovery alone may pass Low Life under Petrified Blood. Every other source, leech included,
                    // stops at the boundary; leech instances stay alive, but their recovery above Low Life is ignored.
                    bool suppressLifeRegen = IsLifeRegenRecoverySuppressed(RecoveryStat);
                    double fortificationExpiryLife = expiredFortification > 0
                        && !LifeRecovery.NonLeechBlocked(RecoveryStat)
                        && RecoveryStat(Stat.RecoverXLifeWhenFortificationExpiresPerFortificationLost) is int perLost and > 0
                        ? ComputeFortifyExpireLifeRecovery(perLost, expiredFortification) : 0;
                    double regenerated = lifeRecovery + periodicLife + itemLifeRegen + defenceRegenLife
                        + (fortificationLife + wardBreakLife + preventedLife + timedRegenLife) * lifeRegenFactor;
                    RageFromLifeRegenerationLocked(player, RecoveryStat, regenerated + siphon.Life);
                    double regeneration = suppressLifeRegen ? 0 : regenerated;
                    if (regeneration > 0 && !vaalPact && !zealotsOath)
                        RegenerateBloodBarrier(player, regeneration, RecoveryStat);
                    double nonFlaskLife = regeneration + leeched.Life + recoupLife + lifeRecharge + fortificationExpiryLife + corpseRecovery + masteryRecovery;
                    // Vaal Pact: "Cannot Recover Life other than from Leech" — only leech recovers life here; the
                    // regeneration, flask, recoup and other non-leech shares are blocked. Their Energy Shield
                    // conversions under Zealot's Oath above still apply (the stats are not removed).
                    bool continuousLife = !suppressLifeRegen;
                    if (continuousLife) nonFlaskLife += siphon.Life;
                    if (flaskRecovered > 0 && RecoveryFlasksRestoreEnergyShield(RecoveryStat))
                        player.EnergyShield.Gain([("flask", flaskRecovered)], esCeiling);
                    if (RecoveryStat(Stat.CannotRecoverLife) != 0) { nonFlaskLife = 0; life = 0; }
                    else if (vaalPact) { nonFlaskLife = leeched.Life; life = 0; }
                    nonFlaskLife += zerphiLife;
                    double elementalHealing = healsElemental && !player.Immune && !LifeRecovery.NonLeechBlocked(RecoveryStat)
                        ? burnWhole + elementalGroundDamage : 0;
                    elementalHealingCarry = elementalHealing > 0 ? elementalHealingCarry + elementalHealing : 0;
                    double wholeHealing = Math.Truncate(elementalHealingCarry);
                    elementalHealingCarry -= wholeHealing;
                    nonFlaskLife += wholeHealing;
                    double chaosHealing = PlayerDamageTaken.IsHealingChaosOverTime(player, now, RecoveryStat)
                        && chaosGroundDamage > 0 && !player.Immune && RecoveryStat(Stat.BaseCannotBeDamaged) == 0
                        && !LifeRecovery.NonLeechBlocked(RecoveryStat)
                        ? chaosGroundDamage : 0;
                    chaosHealingCarry = chaosHealing > 0 ? chaosHealingCarry + chaosHealing : 0;
                    double wholeChaosHealing = Math.Truncate(chaosHealingCarry);
                    chaosHealingCarry -= wholeChaosHealing;
                    nonFlaskLife += wholeChaosHealing;
                    // Server pool updates still correct the approximate flask and leech prediction.
                    lifeUnpredicted |= instantLifeChanged || wholeHealing > 0 || wholeChaosHealing > 0 || life > 0 || zerphiLife > 0 || leeched.Life > 0 || recoupLife > 0 || lifeRecharge > 0 || fortificationExpiryLife > 0 || corpseRecovery > 0
                        || masteryRecovery > 0
                        || (continuousLife && (periodicLife > 0 || itemLifeRegen > 0 || defenceRegenLife > 0 || fortificationLife > 0 || wardBreakLife > 0
                            || timedRegenLife > 0 || preventedLife > 0 || siphon.Life > 0));
                    if (manaRestrictions.TracksManaRecoveryRestrictions)
                    {
                        double allowed = manaRestrictions.ManaRecoverySeconds(recoveryFrom, now);
                        if (allowed < seconds)
                        {
                            if (manaDependsOnMoving)
                            {
                                double moved = player.Walk.MovingSeconds(recoveryFrom, now);
                                double allowedMoving = manaRestrictions.ManaRecoverySeconds(recoveryFrom, now, player.Walk.MovingSeconds);
                                double movingRate = ManaPerSecond(true), stillRate = ManaPerSecond(false);
                                manaRecovery = movingRate * (movingRate > 0 ? allowedMoving : moved)
                                    + stillRate * (stillRate > 0 ? Math.Max(0, allowed - allowedMoving) : seconds - moved);
                            }
                            else if (manaRecovery > 0) manaRecovery *= allowed / seconds;
                        }
                    }
                    AdvanceTincturesLocked(player, now, seconds, recoveryStats, out double tinctureManaDrain,
                        out double tinctureLifeDrain, ref deactivatedTinctures);
                    double earnedMana = mana + manaRecovery + leeched.Mana;
                    if (RecoveryStat(Stat.NoManaRecovery) != 0) earnedMana = Math.Min(0, earnedMana);
                    double manaLossPerSecond = PanelStats.ManaLossPerMinute(RecoveryStat, player.Pools.Mana) / 60;
                    double bladefallSeconds = 0;
                    if (player.BladefallTrarthus is { } activeBlades)
                    {
                        if (activeBlades.SourceLifetime is { } source && !player.GemSourceLifetimes.IsCurrent(source))
                            StopBladefall(player, activeBlades);
                        else bladefallSeconds = Math.Clamp(now - activeBlades.PaidUntil, 0, seconds);
                    }
                    double bladefallMana = BladefallManaSpent(player, bladefallSeconds, waivedManaSeconds);
                    double manaSpent = bladefallMana + tinctureManaDrain + manaLossPerSecond * seconds;
                    double availableManaRecovery = SiphonBlocksManaRecovery(player) || RecoveryStat(Stat.NoManaRecovery) != 0
                        ? 0 : Math.Max(0, earnedMana - manaSpent);
                    var (agnosticSacrifice, agnosticLife) = AgnosticStep(lifeBefore, player.PlayerMaxLife, lifeCap,
                        manaBefore, player.Pools.Mana, seconds, recoveryStats, availableManaRecovery);
                    if (vaalPact || RecoveryStat(Stat.CannotRecoverLife) != 0) agnosticLife = 0;
                    if (agnosticLife > 0) { nonFlaskLife += agnosticLife; lifeUnpredicted = true; }
                    // Share fractional carry between instant leech and periodic recovery so sub-integer remainders are never stranded.
                    if (leech.LifeInstantCarry != 0) { lifeCarry += leech.LifeInstantCarry; leech.LifeInstantCarry = 0; }
                    if (leech.ManaInstantCarry != 0) { manaCarry += leech.ManaInstantCarry; leech.ManaInstantCarry = 0; }
                    uint afterNonFlask;
                    double lifeCarryBefore = lifeCarry, lifeCarryAfter;
                    // Reported below with its sources apart (Split), not on its own.
                    afterNonFlask = PetrifiedBlood.RecoverLife(player, lifeBefore, nonFlaskLife, ref lifeCarry, 1,
                        recoveryCeilingPct, report: false);
                    lifeCarryAfter = lifeCarry;
                    double oneShotLife = fortificationExpiryLife + corpseRecovery + masteryRecovery + wholeHealing + wholeChaosHealing + agnosticLife;
                    // Damage over time that unspent recovery at the life ceiling covers keeps the player on Full Life.
                    bool recoveryCoversDot = !dissolutionActive && !HardcoreProgressBlocked(player)
                        && RecoveryStat(Stat.CannotRecoverLife) == 0;
                    int burnCovered = recoveryCoversDot ? RecoveryCoveredBurn(player, recoveryCeilingPct, lifeCap,
                        lifeBefore, afterNonFlask, nonFlaskLife - oneShotLife, lifeBurn, burnStep) : 0;
                    uint afterBurn = dissolutionActive
                        ? (lifeBurn > 0 ? (uint)Math.Max(1, Math.Min(afterNonFlask, player.PlayerLifeCap)) : afterNonFlask)
                        : DissolutionOfTheFlesh.ApplyBurn(player, afterNonFlask, lifeBurn - burnCovered, now, RecoveryStat);
                    if (tinctureLifeDrain > 0)
                        afterBurn = RecoveryPool.Advance(afterBurn, lifeCap, -tinctureLifeDrain, ref player.TinctureEffects.LifeBurnCarry, minimum: 1);
                    uint flaskCap = recoveryCeilingPct < 100
                        ? Math.Min(lifeCap, Math.Max(afterBurn, (uint)((long)player.PlayerMaxLife * recoveryCeilingPct / 100)))
                        : lifeCap;
                    player.PlayerLife = lifeAfter = RecoveryPool.Advance(afterBurn, flaskCap, life, ref flaskCarry);
                    // Reported once Life is committed above (a listener sees the new value), up to the ceiling recovery
                    // really had:
                    // Petrified Blood's Low Life and a "cannot recover above X%" ceiling can hold it below the
                    // unreserved maximum.
                    if (nonFlaskLife > 0 && GameEvents.PlayerRecovered.Any)
                    {
                        // Parts that the rules above zeroed are left out, so they cannot be reported as recovered or
                        // wasted.
                        bool cannotRecover = RecoveryStat(Stat.CannotRecoverLife) != 0;
                        double lifeRegen = vaalPact || cannotRecover ? 0 : regeneration;
                        double lifeRecoupPart = vaalPact || cannotRecover ? 0 : recoupLife;
                        double lifeLeech = cannotRecover ? 0 : leeched.Life;
                        RecoveryReport.Split(player, "life", lifeBefore, afterNonFlask,
                            PetrifiedBlood.RecoveryMaximum(player, lifeBefore, recoveryCeilingPct), 0,
                            [("regen", lifeRegen), ("leech", lifeLeech), ("recoup", lifeRecoupPart), ("other",
                                nonFlaskLife - lifeRegen - lifeLeech - lifeRecoupPart)],
                            lifeCarryBefore, lifeCarryAfter);
                    }
                    RecoveryReport.Pool(player, "life", "flask", afterBurn, lifeAfter, life, flaskCap);
                    uint bladefallPayment = 0;
                    if (player.BladefallTrarthus is { PaysLife: true, Ended: false, OutOfLife: false } blades)
                    {
                        bladefallPayment = Lifetap.PayOngoingLife(lifeAfter, blades.CostPerMinute * bladefallSeconds / 60,
                            ref blades.LifeCostCarry, out blades.OutOfLife);
                        player.PlayerLife = lifeAfter -= bladefallPayment;
                        RecordBladefallLifeSpent(player, blades, bladefallPayment, now, recoveryStats);
                    }
                    // Blood Rage and other life degeneration that unspent excess recovery above already covers at the
                    // active ceiling: cancel the whole-point loss instead of wasting the recovery and then subtracting
                    // the damage, which made the client's predicted Life flicker by 1 (an S→C 0x1b1 every frame). The
                    // DoT still ran (Energy Shield, mana, GameEvents.PlayerDamageOverTime and the recharge delay).
                    bool netDotLoss = ShouldNetRecoveryDotLoss(player, recoveryCeilingPct, lifeCap, lifeBefore,
                        afterBurn, lifeAfter, lifeBurn, tinctureLifeDrain, bladefallPayment, nonFlaskLife, oneShotLife,
                        life, stepDotDamage, trapLoss, dissolutionActive, HardcoreProgressBlocked(player),
                        RecoveryStat(Stat.CannotRecoverLife) != 0);
                    // Trap degeneration can kill; keep the same current-owner recovery and death publication gates.
                    if (!netDotLoss && lifeTrap > 0 && !HardcoreProgressBlocked(player))
                    {
                        uint targetAfterTrap = dissolutionActive
                            ? Math.Min(lifeAfter, lifeCap)
                            : (uint)Math.Max(0, (long)lifeAfter - trapLoss);
                        player.PlayerLife = lifeAfter = VaalImmortalCallLife(player, targetAfterTrap, now);
                        if (trapDeath = lifeAfter == 0) { player.InvalidateIncomingHits(); ClearWardBreakOnDeath(player); }
                        RecordHardcoreDeath(player);
                    }
                    // Petrified Blood's own life loss is not damage and cannot be mitigated; it may kill, through the
                    // same death gates as trap degeneration.
                    double pbLoss = player.PetrifiedBlood.Take(now);
                    if (InGracePeriod(player)) pbLoss = 0;
                    int equipmentLossRate = InTown(player) || IsNonCombatHub(player) || player.Immune
                        || HardcoreProgressBlocked(player)
                        ? 0 : RecoveryStat(Stat.LifeDegenerationPerMinuteNotInGrace);
                    double equipmentLossStep = equipmentLossRate > 0
                        ? equipmentLossRate / 60d * player.EntryProtection.UnprotectedSeconds(recoveryFrom, now)
                        : 0;
                    equipmentLifeLossCarry = equipmentLossRate > 0
                        ? equipmentLifeLossCarry + equipmentLossStep
                        : 0;
                    long equipmentLoss = (long)Math.Min(uint.MaxValue, Math.Truncate(equipmentLifeLossCarry));
                    equipmentLifeLossCarry -= equipmentLoss;
                    double? unusedLife = recoveryCoversDot && (netDotLoss || lifeTrap <= 0)
                        && UnusedLifeRecovery(player, recoveryCeilingPct, lifeCap, lifeBefore, afterBurn, lifeAfter,
                            lifeBurn, tinctureLifeDrain, bladefallPayment, nonFlaskLife, oneShotLife, life) is (var continuousUnused, _)
                        ? Math.Max(0, continuousUnused - (netDotLoss ? trapLoss : 0))
                        : null;
                    // Equipment life loss covered by unspent continuous recovery at the ceiling keeps Full Life steady.
                    long coveredEquipmentLoss = equipmentLoss > 0 && unusedLife is > 0 and var availableLife
                        ? availableLife + 1e-9 >= equipmentLossStep
                            ? equipmentLoss
                            : (long)Math.Min(equipmentLoss, Math.Floor(availableLife))
                        : 0;
                    long uncoveredEquipmentLoss = equipmentLoss - coveredEquipmentLoss;
                    lifeLost = lifeBurn > 0 || (!netDotLoss && lifeTrap > 0) || tinctureLifeDrain > 0 || pbLoss > 0
                        || uncoveredEquipmentLoss > 0
                        || player.BladefallTrarthus is { PaysLife: true, Ended: false };
                    if ((pbLoss > 0 || uncoveredEquipmentLoss > 0) && lifeAfter > 0 && !HardcoreProgressBlocked(player))
                    {
                        long lostLife = uncoveredEquipmentLoss + (long)Math.Round(pbLoss, MidpointRounding.AwayFromZero);
                        player.PlayerLife = lifeAfter = VaalImmortalCallLife(player,
                            (uint)Math.Max(0, (long)lifeAfter - lostLife), now);
                        if (lifeAfter == 0)
                        {
                            pbDeath = pbLoss > 0;
                            player.InvalidateIncomingHits();
                            ClearWardBreakOnDeath(player);
                        }
                        RecordHardcoreDeath(player);
                    }
                    // The continuous recovery still unspent at the ceiling covers the damaging ailments' Life loss next.
                    ailmentCover.Value = recoveryCoversDot && pbLoss <= 0 && uncoveredEquipmentLoss == 0
                        && unusedLife is { } remainingLife
                        ? ailmentCover.Value - Math.Floor(ailmentCover.Value)
                            + Math.Max(0, remainingLife - equipmentLossStep)
                        : 0;
                    lifeCommitted = player.PlayerLife;
                    bool survived = CompleteResourceRecoveryLocked(player, recoveryFrom, now, recoveryStats,
                        earnedMana, manaBefore, manaCap, ref manaCarry, manaSpent: manaSpent + agnosticSacrifice,
                        manaIntegratedBySource: true, bladefallMana: bladefallMana, lifeRecoveryCover: ailmentCover,
                        manaRegen: manaRecovery, manaLeech: leeched.Mana, manaFlask: mana);
                    manaRestrictions.ForgetManaRestrictionsThrough(now);
                    lifeAfter = player.PlayerLife;
                    if (player.BladefallTrarthus is { } draining && (draining.OutOfMana || draining.OutOfLife))
                        StopBladefall(player, draining);
                    if (survived)
                    {
                        RecoverOnReachingLowLifeLocked(player, lifeBefore, recoveryStats);
                        lifeAfter = player.PlayerLife;
                        CheckTinctureResourceDeactivationLocked(player, now, recoveryStats, ref deactivatedTinctures);
                    }
                    // The once-per-transition Loyalty triggers: Energy Shield Recharge started, Low Life reached.
                    LoyaltyResourceStateLocked(player, recoveryStats, now);
                    if (!survived) DieInStepLocked();
                    else
                    {
                        // The client's own Life step must stop at the same Low Life boundary and "cannot recover above
                        // X%" ceiling. Publish the real recovery rate only while Life is more than a short prediction
                        // margin below them; inside the margin, the server's own updates finish the recovery, so the
                        // client cannot predict across the boundary.
                        uint lowLife = (uint)((long)player.PlayerMaxLife * LowLifeThresholdPct(recoveryStats) / 100);
                        // An expired flask can include an instant end bonus. Never extrapolate that amount.
                        double flaskLife = seconds > 0 && ended.Count == 0 ? life / seconds : 0;
                        double leechLife = seconds > 0 && RecoveryStat(Stat.CannotRecoverLife) == 0 ? leeched.Life / seconds : 0;
                        double nonFlaskRate = (suppressLifeRegen ? 0 : lifeRate) + leechLife;
                        bool atCeiling = PetrifiedBlood.LifeCeilingReached(player, lifeAfter, recoveryCeilingPct,
                            PetrifiedBlood.RecoveryMargin(nonFlaskRate + flaskLife));
                        bool recoveryBlocked = atCeiling || player.PetrifiedBlood.Active && lifeAfter > 0
                            && (long)lifeAfter + PetrifiedBlood.RecoveryMargin(nonFlaskRate) >= lowLife;
                        // Only flask recovery can pass Petrified Blood's Low Life boundary. Neither can pass a hard cap.
                        if (seconds > 0)
                            predictedRecoveryChanged = UpdatePredictedRecovery(player,
                                atCeiling ? 0 : flaskLife + (recoveryBlocked ? 0 : leechLife),
                                RecoveryStat(Stat.NoManaRecovery) != 0 ? 0 : ((ended.Count == 0 ? mana : 0) + leeched.Mana) / seconds);
                        if (recoveryBlocked != player.PetrifiedBlood.SentRecoveryBlocked)
                        {
                            player.PetrifiedBlood.SentRecoveryBlocked = recoveryBlocked;
                            (pbRateChanged, pbRateBlocked) = (true, recoveryBlocked);
                        }
                        manaAfter = player.PlayerMana;
                        leech.ClearFull(now, lifeAfter >= lifeCap, manaAfter >= manaCap,
                            player.EnergyShield.Current >= player.EnergyShield.Maximum);
                        // The client predicts a plain regeneration step from its life recovery rate: no update for it,
                        // until a source it cannot know, a loss, new rates, Petrified Blood's blocked rate, the cap, or
                        // the sent rate rounding to zero (then the client predicts nothing and the orb would freeze).
                        if (!lifeMarkedBefore && !lifeUnpredicted && !lifeLost && !ratesRead && !pbRateChanged
                            && player.PetrifiedBlood.SentRecoveryBlocked != true && lifeAfter > lifeBefore && lifeAfter == lifeCommitted
                            && lifeAfter < lifeCap && Math.Round(lifeRate * 60) > 0 && !ClientLifeRecoveryZeroed(player))
                            predictLife = true;
                    }
                }
            }
            finally
            {
                var recovered = recoveryReports.Detach();
                stepMutation.Dispose();
                recovered.Publish();
            }
            // The recovery listeners ran after the step's writes and may have changed the pools: what is sent follows
            // them. A change of theirs is one the client cannot predict, and a listener that left no Life kills the
            // player as the step's own lethal loss does. A listener that also processed the death (PlayerDied) already
            // advanced the epoch and notified it: invalidating again would move past that notification and process the
            // same death twice.
            if (!dead)
            {
                if (player.PlayerLife == 0)
                {
                    using (ProjectileMutation(player, advance: false))
                    {
                        bool notified = player.DeathNotificationEpoch == player.IncomingHitEpoch;
                        if (!notified) player.InvalidateIncomingHits();
                        LeechOf(player).Clear(now);
                        FortificationOf(player).Clear();
                        player.EnergyShield.Empty();
                        ClearWardBreakOnDeath(player);
                        if (!notified) RecordHardcoreDeath(player);
                        // Notified: the step's lethal epoch is the processed death's, so its notification below is
                        // skipped.
                        DieInStepLocked();
                    }
                }
                else
                {
                    if (player.PlayerLife != lifeAfter) (instantLifeChanged, predictLife) = (true, false);
                    if (player.PlayerMana != manaAfter) instantManaChanged = true;
                    (lifeAfter, manaAfter) = (player.PlayerLife, player.PlayerMana);
                    if (predictLife) player.Frames.Area?.Life.LifePredicted(player);
                }
            }
            if (pulseCleanseCurses && !dead)
            {
                await CleanseTimeOfNeedCursesAsync(player);
                if (!PlayerUpdatesCurrent(player, updates)) return;
            }
            if (pbRateChanged && !dead && !predictedRecoveryChanged)
            {
                await SendPetrifiedBloodRecoveryRate(player, pbRateBlocked);
                if (!PlayerUpdatesCurrent(player, updates)) return;
            }
            if (dead) predictedRecoveryChanged = UpdatePredictedRecovery(player, 0, 0);
            if (predictedRecoveryChanged)
            {
                await SendPredictedRecovery(player);
                if (!PlayerUpdatesCurrent(player, updates)) return;
            }
            if (ailmentDeathEpoch is int lethalEpoch)
                await PlayerDiedAtEpoch(player,
                    trapDeath ? "0x0055 lethal trap degeneration"
                        : pbDeath ? "0x0055 Petrified Blood life loss" : "0x0055 lethal resource loss", lethalEpoch,
                    deathKind: InstanceProtocol.DeathKindDegen,
                    cause: pbDeath && !trapDeath ? DeathCause.PetrifiedBlood : DeathCause.Unspecified);
            if (!PlayerUpdatesCurrent(player, updates)) return;
            await SendPlayerEnergyShield(player);
            if (!PlayerUpdatesCurrent(player, updates)) return;
            if (deactivatedTinctures is { Count: > 0 })
                await SendTinctureBarInactive(player, deactivatedTinctures);
            if (player.TinctureEffects.DrainPendingAdjacentCharges() is { Count: > 0 } adjacentFlaskCharges)
                await SendTinctureAdjacentFlaskCharges(player, adjacentFlaskCharges);
            await PublishFlaskChanges(player);
            if (!PlayerUpdatesCurrent(player, updates)) return;
            if (dead)
            {
                if (!PlayerUpdatesCurrent(player, updates)) return;
                ended.AddRange(player.FlaskEffects.End(_ => true));
                await EndFlaskEffects(player, ended, "death");
                if (!PlayerUpdatesCurrent(player, updates)) return;
                return;
            }
            if (rf is not null && lifeAfter == 1 && player.EnergyShield.Current == 0)
                await EndRighteousFire(player, "one life and no energy shield", rf);
            if (!PlayerUpdatesCurrent(player, updates)) return;
            if ((lifeAfter != lifeBefore || instantLifeChanged) && ailmentDeathEpoch is null) Note(null);
            if (!PlayerUpdatesCurrent(player, updates)) return;
            if (manaAfter != manaBefore || instantManaChanged) await SendPlayerMana(player, null, lifeToo: false);
            if (!PlayerUpdatesCurrent(player, updates)) return;
            bool lifeFull = lifeAfter == LifeCap(player), manaFull = manaAfter == manaCap;
            if (!PlayerUpdatesCurrent(player, updates)) return;
            ended.AddRange(player.FlaskEffects.End(e => e.EndsWhenFull(lifeFull, manaFull)));
            if (ended.Count > 0)
                await EndFlaskEffects(player, ended, $"life {lifeAfter}/{LifeCap(player)}, mana {manaAfter}/{manaCap}");
            if (!PlayerUpdatesCurrent(player, updates)) return;
        });
    }

    /// <summary>The Agnostic (<c>keystone_miracle_of_thaumaturgy</c>): while not on Full Life, sacrifice 20% of
    /// Maximum Mana per second to recover that much Life (stopping when Mana is 0 or Life reaches Full Life).</summary>
    public static (double ManaSacrificed, double LifeRecovered) AgnosticStep(uint currentLife, uint maxLife, uint lifeCap,
        uint currentMana, uint maxMana, double seconds, IReadOnlyDictionary<uint, int> stats, double availableExtraMana = 0)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (Get(Stat.KeystoneMiracleOfThaumaturgy) == 0 || currentLife == 0 || maxLife == 0 || maxMana == 0 || seconds <= 0)
            return (0, 0);
        if (CountsAsFullLife(currentLife, maxLife, stats)) return (0, 0);
        double availableMana = Math.Max(0, currentMana + availableExtraMana);
        if (availableMana <= 0) return (0, 0);
        double sacrifice = Math.Min(availableMana, maxMana * 0.20 * seconds);
        if (LifeRecovery.NonLeechBlocked(Get)) return (sacrifice, 0);
        double scale = Math.Max(0, 1 + Get(Stat.LifeRecoveryRatePlusPct) / 100.0) * PanelStats.MapRecoveryMultiplier(Get);
        if (scale <= 0) return (sacrifice, 0);
        int thresholdPct = Get(Stat.FullLifeThresholdPctOverride) is int v and > 0 and < 100 ? v : 100;
        uint fullTarget = (uint)Math.Ceiling((double)maxLife * thresholdPct / 100.0);
        if (lifeCap >= fullTarget && currentLife < fullTarget)
            sacrifice = Math.Min(sacrifice, (fullTarget - currentLife) / scale);
        return (sacrifice, sacrifice * scale);
    }

    // Called under the combat lock. Advance deadlines and consume accrued recovery without paying it into pools.
    public static void DiscardLoadingRecovery(Player player, double now)
    {
        LeechOf(player).TakeRecovery(now);
        FortificationOf(player).TakeRecovery(now);
        FortificationOf(player).TakeExpiredStacks(now);
        FortificationOf(player).State.TakeEnds();
        player.WardBreak.TakeLifeAndEnergyShieldRecovery(now);
        player.Unhinged.HitRecovery.Take(now);
        player.HitRegenRecovery.Take(now);
        player.CastRegenRecovery?.Take(now);
        player.BlockRegenRecovery?.Take(now);
        player.SavageRegenRecovery?.Take(now);
        SiphonRegenerationByPlayer.Remove(player);
        ScheduleSiphonPulse(player, null);
        player.LifeRecoup.Take(now);
        if (ShieldRecoup.TryGetValue(player, out var recoup)) recoup.Take(now);
        DiscardDivineShieldLoading(player, now);
        DiscardGhostDanceLoading(player, now);
        DiscardResourceLoadingRecovery(player, now);
    }

    // The ended flask effects' buffs come off the player (S→C 0x1c2).
    public static async Task EndFlaskEffects(Player player, List<Flasks.Effect> ended, string why)
    {
        if (FinishRecoveryFlaskEffects(player, ended, why)) await SendCharacterStats(player, PlayerStatChange.Flasks);
    }

    static bool FinishRecoveryFlaskEffects(Player player, List<Flasks.Effect> ended, string why)
    {
        foreach (var e in ended)
            if (FlaskBuffs && e.Buff != 0) { player.Area.Buffs.Clear(player.Id, e.BuffRow, player.Id, tag: e.Buff); Note($"player buff {e.Buff}: flask {e.Slot} effect ends ({why})"); }
            else Console.WriteLine($"[gateway] {player.Connection.Remote} flask {e.Slot} effect ends ({why})");
        if (FlaskBuffs) EndRecoveryUniqueFlaskBuffs(player);
        // A life, mana or hybrid flask's "during effect" mods end with its recovery; plain recovery flasks can also
        // satisfy "_during_any_flask_effect" item modifiers when the last active recovery flask ends.
        if (player.Links.Count > 0 && ended.Count > 0)
        {
            double now = AreaTime(player);
            foreach (var effect in RecoveryManaWaiverEffects(player))
                if (ended.Any(finished => ReferenceEquals(finished, effect))) RememberLinkedManaWaiverEnd(player, effect, now);
        }
        bool changed = player.RecoveryFlaskStats.Prune(player.FlaskEffects);
        bool arcaneSurgeEnded = ended.Any(e => e.RestoresMana) && !player.FlaskEffects.AnyMana
            && StatSourceValues(player).GetValueOrDefault(Stat.ArcaneSurgeDuringManaFlaskEffect) != 0;
        if (changed || arcaneSurgeEnded) RecomputePoolsAndSpeed(player);
        bool endedLifeFlask = ended.Any(e => e.LifePerSecond > 0 && e.BuffRow != 0) && !player.FlaskEffects.AnyLife;
        bool carrierChanged = ended.Count > 0 && ((!player.FlaskEffects.Any || endedLifeFlask)
            && EffectRules.HasCarrierRules(player, ItemCarrier) || EffectRules.HasDuringFlaskWornRules(player));
        if (carrierChanged) MarkPlayerStats(player, PlayerStatStep.Sources);
        bool conditionalChanged = !changed && (!player.FlaskEffects.Any || endedLifeFlask) && ended.Count > 0 && EnsureConditionalItemPools(player);
        if (changed) Console.WriteLine($"[gateway] {player.Connection.Remote} recovery flask during effect ends ({why})");
        return changed || conditionalChanged || arcaneSurgeEnded || carrierChanged;
    }

    static readonly string[] ArmourEvasionRegenInputs = ["armour", "evasion", "elapsed_seconds"];
    static readonly string[] RighteousFireBurnDpsInputs = ["basis", "increased_pct", "more_factor"];

    // Each entry grants more or less damage to this fire area DoT once its support is admitted.
    static readonly uint[] RighteousFireSupportMore =
    [
        Stat.SupportBurningDamagePlusPctFinal, Stat.SupportGemElementalDamagePlusPctFinal,
        Stat.SupportAreaConcentrateAreaDamagePlusPctFinal, Stat.SupportEfficacyDamageOverTimePlusPctFinal,
        Stat.SupportRapidDecayDamageOverTimePlusPctFinal, Stat.SupportReducedDurationDamagePlusPctFinal,
        Stat.CastOnDamageTakenDamagePlusPctFinal,
    ];

    static readonly uint[] RighteousFireSpellSupportMore =
    [
        Stat.SupportControlledDestructionSpellDamagePlusPctFinal, Stat.SupportEfficacySpellDamagePlusPctFinal,
        Stat.SupportCastOnCritSpellDamagePlusPctFinal, Stat.SupportCastOnMeleeKillSpellDamagePlusPctFinal,
        Stat.CastOnWardBreakDamagePlusPctFinal,
        Stat.DelveModSpellDamagePlusPctFinal, Stat.ActiveSkillSpellDamagePlusPctFinal,
    ];

    // The retained fire keeps its ring and source lease. A changed support (for example a level
    // modifier) can change the base percentages without replacing that active gem.
    internal static double RighteousFireBaseDps(Player player, RighteousFireState rf,
        IReadOnlyDictionary<uint, int> own, bool self)
    {
        int life = self ? own.GetValueOrDefault(Stat.BaseNonlethalFireDamagePctOfMaximumLifeTakenPerMinute, rf.BurnPctPerMinute)
            : own.GetValueOrDefault(Stat.BaseRighteousFirePctOfMaxLifeToDealToNearbyPerMinute, rf.DamagePctPerMinute);
        int shield = self ? own.GetValueOrDefault(Stat.BaseNonlethalFireDamagePctOfMaximumEnergyShieldTakenPerMinute, rf.EnergyShieldBurnPctPerMinute)
            : own.GetValueOrDefault(Stat.BaseRighteousFirePctOfMaxEnergyShieldToDealToNearbyPerMinute, rf.EnergyShieldDamagePctPerMinute);
        int mana = self ? own.GetValueOrDefault(Stat.BaseNonlethalFireDamagePctOfMaximumManaTakenPerMinute, rf.ManaBurnPctPerMinute)
            : own.GetValueOrDefault(Stat.BaseRighteousFirePctOfMaxManaToDealToNearbyPerMinute, rf.ManaDamagePctPerMinute);
        return (player.PlayerMaxLife * (double)life + player.Pools.EnergyShield * (double)shield
            + player.Pools.Mana * (double)mana) / 6000d;
    }

    static double RighteousFireEnemyDps(Player player, double basis,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int> own) =>
        ScaleRighteousFireDps(basis, playerStats, own)
            * Slayer.DamageMore(playerStats.GetValueOrDefault, uniqueTarget: false)
            * UnboundAvatarElementalMore(player, playerStats);

    static double ScaleRighteousFireDps(double basis,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int> own)
    {
        int Own(uint key) => own.GetValueOrDefault(key);
        double Combined(uint key) => (double)playerStats.GetValueOrDefault(key) + own.GetValueOrDefault(key);
        if (DamageStats.ProhibitedOverTime(DamageType.Fire, Own)) return 0;
        double increased = Combined(Stat.DamagePlusPct) + Combined(Stat.OnWeaponGlobalDamagePlusPct) + Combined(Stat.FireDamagePlusPct) + Combined(Stat.ElementalDamagePlusPct)
            + Combined(Stat.DamageOverTimePlusPct) + Combined(Stat.FireDamageOverTimePlusPct) + Combined(Stat.BurnDamagePlusPct)
            + Combined(Stat.DamageOverTimePlusPctWithSpells)
            + Combined(Stat.AreaDamagePlusPct) + Combined(Stat.RighteousFireDamagePlusPct);
        double spellMore = 1;
        if (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
        {
            int Caster(uint key) => playerStats.GetValueOrDefault(key);
            increased += Combined(Stat.SpellDamagePlusPct);
            if (Combined(Stat.StrongCasting) != 0) increased += DamageStats.StrengthDamageBonus(Caster);
            spellMore = PlayerHitDamage.SpellDamageMore(Caster, DamageTypeHistory.Fire);
            foreach (uint stat in RighteousFireSpellSupportMore)
                spellMore *= Math.Max(0, 1 + Own(stat) / 100d);
        }
        double dps = basis * Math.Max(0, 100 + increased) / 100 * spellMore;
        if (Quantities.HasOverrides)
            dps = Quantities.OfDouble("righteous_fire_burn_dps", dps, RighteousFireBurnDpsInputs,
                [basis, increased, spellMore]);
        foreach (uint stat in RighteousFireSupportMore) dps *= Math.Max(0, 1 + Own(stat) / 100d);
        double dotMultiplier = Combined(Stat.DotMultiplierPlus) + Combined(Stat.FireDotMultiplierPlus)
            + Combined(Stat.DamageOverTimeMultiplierPlusWithSpells);
        dps = dps * Math.Max(0, 100 + dotMultiplier) / 100;
        return dps
            * DamageStats.ElementalMore(playerStats.GetValueOrDefault(Stat.CombinedElementalDamagePlusPctFinal))
            * Game.SupportedDotMore(DamageType.Fire,
                key => ActorScale.Saturate((long)playerStats.GetValueOrDefault(key) + Own(key)), lifetap: false);
    }

    // Righteous Fire's burn: a damage aura (DamageAuras.cs) around the player, its fire damage a share of the player's
    // maximum life and energy shield per minute, with its aura buff on the hostile monsters inside.
    static void StartRighteousFireBurn(Player player, RighteousFireState rf)
    {
        (DamageOverTime Damage, IReadOnlyDictionary<uint, int> Stats, KillLootSupport Loot) BuildDamage(double seconds, bool consume)
        {
            using var scope = new PlayerStatScope(player, fresh: true);
            var stats = new Dictionary<uint, int>(CharacterPlayerStats(player));
            var supported = CurrentRighteousFireSkillLocked(player, rf);
            double perSecond = supported is { } gem
                ? RighteousFireEnemyDps(player, RighteousFireBaseDps(player, rf, gem.Stats, self: false), stats, gem.Stats)
                    * RighteousFireTimedSupportFactor(rf, AreaTime(player), seconds, consume)
                : 0;
            return (new SkillDamageContext(SkillHitKind.Spell, stats).OverTime(new DamageOverTime(DamageType.Fire, perSecond, seconds)),
                stats, KillLootSupport.Read(supported?.Stats));
        }
        StartDamageAura(player, new DamageAura
        {
            Name = "Righteous Fire",
            AppliesBurning = true,
            RighteousFireOwner = player,
            Radius = () => rf.Radius,
            BuffRow = RighteousFireAuraBuffRow,
            Skill = rf.Skill,
            Visual = rf.AuraVisual,
            Marks = rf.Auras,
            Running = () => RighteousFireCurrentLocked(player, rf),
            Valid = () =>
            {
                if (CurrentRighteousFireSkillLocked(player, rf) is not null) return true;
                if (PlanRighteousFireDetachLocked(player, rf) is { } stale)
                    QueueRighteousFireCleanupLocked(player, stale, "stale Righteous Fire consumer retired");
                return false;
            },
            Active = () => player.PlayerLife > 0 && !InGracePeriod(player),
            SourceCurrent = () => RighteousFireOwnerCurrentLocked(player, rf) && !InGracePeriod(player),
            Damage = seconds => BuildDamage(seconds, consume: true),
            CompareDps = seconds => BuildDamage(seconds, consume: false).Damage.DamagePerSecond,
        });
    }

    // The quest flags the permanent Kitava resistance penalty mirrors (ResistancePenalty): the Act 5 pair and the
    // Act 10 pair. A change to any of them rebuilds the pools (SetQuestFlags), because the overcapped-resistance
    // modifiers (ResistanceOvercap) read the penalty.
    public static readonly string[] ResistancePenaltyAct5 = ["a5q6-CompletedBoss", "SinOnKitavaDefeat"],
        ResistancePenaltyAct10 = [Quests.EndGameAvailable, "a10q3-UsedRewardBook"];

    // The permanent resistance penalty from Kitava: -30% after the Act 5 encounter and another -30% after the final
    // Act 10 Kitava. It is a quest penalty, not a buff/aura: the client keeps it through its quest flags, and the server
    // mirrors it from the same flags. (In the 3.29.3b tables QuestStaticRewards 38 is a5q6-CompletedBoss and 39 is
    // EndGameAvailable, set when Kitava dies in The Feeding Trough; a10q3-UsedRewardBook, Lani's book after him, implies
    // it. EndGameAvailable counts only once earned: every character is given it for the Atlas (in a hideout and the maps
    // only until then, Quests.EndgameOnly), Player.UnearnedQuestFlags.
    // a9q5-KilledBoss is the Act 9 boss and does not grant it.)
    public static int ResistancePenalty(Player player)
    {
        bool act5, act10;
        act5 = ResistancePenaltyAct5.Any(player.Character.HasQuestFlag);
        act10 = ResistancePenaltyAct10.Any(player.Character.EarnedQuestFlag);
        return (act5 ? -30 : 0) + (act10 ? -30 : 0);
    }

    // Whether a quest-flag change moves the Kitava resistance penalty.
    public static bool ChangesResistancePenalty(IEnumerable<string> changed) =>
        changed.Any(ResistancePenaltyAct5.Concat(ResistancePenaltyAct10).Contains);

    static HashSet<string> PvpAreaIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Loads PvP <c>WorldAreas</c> ids at startup (<c>GameModule.LoadData</c>).</summary>
    public static void LoadDeathPenaltyData()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("WorldAreas"))
            foreach (var row in ClientTables.Table("WorldAreas"))
                if (!row.IsNull("PVPType") && row.Text("Id") is { Length: > 0 } id) ids.Add(id);
        PvpAreaIds = ids;
    }

    /// <summary>Retail Standard death experience penalty percentage, by the area of death (the wiki's Experience page,
    /// Death): 0% in Acts 1–5 and the Normal Labyrinth, 5% in Acts 6–10 and the Cruel and Merciless Labyrinths, 10% in
    /// any area opened from the map device and the Eternal Labyrinth. Any other area (the Azurite Mine, a campaign Vaal
    /// side area) goes by its level against the same ranges: Act 5 ends at area level 45, Act 10 at 67. Never in
    /// Hardcore, towns, hideouts, PvP areas or an area that prevents the loss.</summary>
    public static int DeathExperiencePenaltyPercent(Player player)
    {
        if (ForceHardcore || player.Character.Hardcore || InTown(player)
            || HideoutCatalog.ByArea(player.Layout.Hash) is not null
            || PvpAreaIds.Contains(player.Layout.Id) || AreaPreventsExperienceLoss(player)
            || WaivesLinkTargetDeathXpPenalty(player)) return 0;
        if (player.Layout.Id is "DeepwaterEncounter" or "DeepwaterEncounterVoyage"
            && MapRunOf(player) is { Area.Level: > 0 } deepwater)
            return deepwater.Area.Level switch { >= 68 => 10, >= 45 => 5, _ => 0 };
        if (player.Instance?.Map is not null || MapDevices.IsMapArea(player.Layout.Hash)) return 10;
        if (LabyrinthDay.DifficultyOf(player.Layout.Id) is int labyrinth) return labyrinth switch { 1 => 0, 4 => 10, _ => 5 };
        if (CampaignCombatAreas.TryGetValue(player.Layout.Id, out int act)) return act <= 5 ? 0 : 5;
        int level = ServerLevels.PlayedLevel(player.Layout.Id, player.Seed);
        return level >= 68 ? 10 : level > 45 ? 5 : 0;
    }

    /// <summary>Applies the Standard death XP penalty, clamped to the current level's starting XP so a character never
    /// de-levels, and persists the updated experience. Lock order matches <see cref="RecordExperienceGain"/>.</summary>
    public static (int Percent, uint Before, uint After) ApplyDeathExperiencePenalty(Player player) =>
        ApplyDeathExperiencePenalty(player, DeathExperiencePenaltyPercent(player));

    public static (int Percent, uint Before, uint After) ApplyDeathExperiencePenalty(Player player, int percent)
    {
        var result = ApplyDeathExperiencePenalty(player, (decimal)percent);
        return ((int)result.Percent, result.Before, result.After);
    }

    static bool AreaPreventsExperienceLoss(Player player) =>
        NativeAreaRule(player.Layout.Hash, Stat.MapPlayerLoseNoExperienceOnDeath) > 0
        || MapModsOf(player)?.Get(Stat.MapPlayerLoseNoExperienceOnDeath) > 0;

    static (decimal Percent, uint Before, uint After) ApplyDeathExperiencePenalty(Player player, decimal percent)
    {
        if (percent <= 0 || AreaPreventsExperienceLoss(player))
            return (0, player.Character.Experience, player.Character.Experience);
        var updates = LevelUpdatesFor(player);
        uint before, after;
        bool atCap;
        lock (updates.Gate)
        {
            uint start = player.Character.Experience;
            atCap = GameServer.Core.World.Progression.LevelFor(start, CharacterStats.LevelStarts)
                >= CharacterStats.LevelStarts.Count;
            (before, after) = CharacterSaves.AddExperience(CharacterName(player), start, xp =>
            {
                int level = GameServer.Core.World.Progression.LevelFor(xp, CharacterStats.LevelStarts);
                if (level < 1 || level >= CharacterStats.LevelStarts.Count) return xp;
                uint floor = CharacterStats.LevelStarts[level - 1];
                uint next = CharacterStats.LevelStarts[level];
                ulong loss = (ulong)((next - floor) * percent / 100);
                return xp > floor + loss ? (uint)(xp - loss) : floor;
            });
            if (after != before)
            {
                CharacterSaves.SaveExperience(CharacterName(player));
                player.Character.Experience = after;
                updates.Revision++;
            }
        }
        return atCap ? (0, before, after) : (percent, before, after);
    }

    // The player's final uncapped resistance for one damage type: the passive/gear modifier plus the Kitava quest
    // penalty and scorch, then Tempered by War's 50% less Cold and Lightning resistance before capping.
    public static int Resistance(Player player, DamageType type)
    {
        if (player.Pools.ZeroElementalResistance && DamageTypes.IsElemental(type)) return 0;
        if (player.StatSourcesCache?.Sources is { } zeroSources)
        {
            if (DamageTypes.IsElemental(type) && zeroSources.GetValueOrDefault(Stat.ZeroElementalResistance) != 0) return 0;
            uint zeroStat = type switch
            {
                DamageType.Fire => Stat.ZeroFireResistance,
                DamageType.Cold => Stat.ZeroColdResistance,
                DamageType.Lightning => Stat.ZeroLightningResistance,
                DamageType.Chaos => Stat.ZeroChaosResistance,
                _ => 0,
            };
            if (zeroStat != 0 && zeroSources.GetValueOrDefault(zeroStat) != 0) return 0;
        }
        var fixedResistances = player.Pools.FixedElementalResistances;
        int? fixedValue = type switch
        {
            DamageType.Fire => fixedResistances.Fire,
            DamageType.Cold => fixedResistances.Cold,
            DamageType.Lightning => fixedResistances.Lightning,
            _ => null,
        };
        if (fixedValue is int value) return value;
        int modifier = type switch
        {
            DamageType.Fire => player.Pools.FireResistance,
            DamageType.Cold => player.Pools.ColdResistance,
            DamageType.Lightning => player.Pools.LightningResistance,
            DamageType.Chaos => player.Pools.ChaosResistance,
            _ => 0,
        };
        if (type == DamageType.Physical) return modifier;
        if (type == DamageType.Chaos && player.Pools.ZeroChaosResistance) return 0;
        int total = ActorScale.Saturate((long)modifier + ResistancePenalty(player) + PlayerScorchedResistance(player, type));
        if (type == DamageType.Chaos && player.StatSourcesCache?.Sources is { } sources)
        {
            int fire = sources.GetValueOrDefault(Stat.ChaosDamageResistancePctPer1PctFireResistance);
            int cold = sources.GetValueOrDefault(Stat.ChaosDamageResistancePctPer1PctColdResistance);
            if (fire != 0) total = ActorScale.Saturate((long)total + (long)fire
                * Math.Clamp(Resistance(player, DamageType.Fire), 0, MaxResistance(player, DamageType.Fire)));
            if (cold != 0) total = ActorScale.Saturate((long)total + (long)cold
                * Math.Clamp(Resistance(player, DamageType.Cold), 0, MaxResistance(player, DamageType.Cold)));
        }
        if (type == DamageType.Chaos && player.Pools.ChaosResistancePerLightningResistance is int perLightning and not 0)
        {
            int lightning = Math.Clamp(Resistance(player, DamageType.Lightning), 0, MaxResistance(player, DamageType.Lightning));
            total = ActorScale.Saturate((long)total + (long)perLightning * lightning);
        }
        total = player.Pools.ResistanceModifiers.Apply(type, total);
        return player.Pools.HalveColdAndLightningResistance && type is DamageType.Cold or DamageType.Lightning
            ? total / 2 : total;
    }

    public static int DamageTakenResistance(Player player, DamageType type) =>
        type == DamageType.Lightning && player.Pools.IgnoreLightningResistance ? 0 : Resistance(player, type);

    // The per-type maximum from Character.ot's 75 plus the passive/gear maximum-resistance modifiers, hard-capped at 90.
    public static int MaxResistance(Player player, DamageType type) => type switch
    {
        DamageType.Fire => player.Pools.FireMaxResistance,
        DamageType.Cold => player.Pools.ColdMaxResistance,
        DamageType.Lightning => player.Pools.LightningMaxResistance,
        DamageType.Chaos => player.Pools.ChaosMaxResistance,
        _ => DamageModel.DefaultMaxResistance,
    };

    // Damage immunities as the damage model sees them, from the same sources the panel's "Immune to X" rows use.
    public static HashSet<DamageType> PlayerImmunities(Player player) => PlayerImmunities(player, null);

    public static HashSet<DamageType> PlayerImmunities(Player player, IReadOnlyDictionary<uint, int>? prepared)
    {
        if (InGracePeriod(player)) return [.. Enum.GetValues<DamageType>()];
        prepared ??= CharacterPlayerStats(player);
        var result = DamageImmunities.From(name => name is var key ? prepared.GetValueOrDefault(key) : 0);
        if (AreaTime(player) < player.PhysicalImmunityUntil || ShadeFormActive(player)) result.Add(DamageType.Physical);
        return result;
    }

    /// <summary>"Unaffected by Burning/Chilled/Shocked Ground": the player's, not their minions'. Burning ground is a
    /// zone's fire damage over time, chilled and shocked ground its chill and shock.</summary>
    public static (bool Burning, bool Chilled, bool Shocked) UnaffectedByGround(Player player)
    {
        bool Has(uint stat, uint virtualStat) => PlayerStat(player, stat) != 0 || PlayerStat(player, virtualStat) != 0;
        return (Has(Stat.UnaffectedByBurningGround, Stat.VirtualUnaffectedByBurningGround),
            Has(Stat.UnaffectedByChilledGround, Stat.VirtualUnaffectedByChilledGround),
            Has(Stat.UnaffectedByShockedGround, Stat.VirtualUnaffectedByShockedGround));
    }

    // Spell Suppression: chance in 0..100 with the conditional passives that hold now (full life, full energy shield,
    // moving, an enemy hit in the last 4 s: PoB's "recently"), the reduction on a successful suppress (40% by default)
    // and its lucky or unlucky roll (PoB's suppressRolls).
    public static (int Chance, int Effect, bool Lucky, bool Unlucky) Suppression(Player player)
    {
        double now = AreaTime(player);
        var stats = SelfCurseConditionInputs(player, conditionTime: now);
        int fullShield = player.PlayerLife > 0 && player.EnergyShield.Full
            ? stats.GetValueOrDefault(Stat.SpellDamagePctSuppressedWhileOnFullEnergyShield) : 0;
        int recent = stats.GetValueOrDefault(Stat.SpellDamagePctSuppressed);
        return (SpellDefences(player, stats, now).Suppression,
            (int)Math.Clamp((long)player.Pools.SpellSuppressionEffect + fullShield + recent, 0, 100),
            player.Pools.SpellSuppressionLucky, player.Pools.SpellSuppressionUnlucky);
    }

    public static (int Suppression, int Dodge) SpellDefences(Player player) =>
        SpellDefences(player, SelfCurseConditionInputs(player), AreaTime(player));

    static (int Suppression, int Dodge) SpellDefences(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        bool fullLife = CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, stats);
        bool fullEnergyShield = player.PlayerLife > 0 && player.EnergyShield.Full;
        bool hitRecently = now - player.LastEnemyHitAt <= RecentlySeconds;
        bool moving = player.Walk.Moving(now);
        return (CharacterStats.SuppressionChance(player.Pools, fullLife, moving, hitRecently, fullEnergyShield),
            CharacterStats.SpellDodgeChance(player.Pools, fullLife, moving, hitRecently, fullEnergyShield));
    }

    static bool DodgesSpellHit(Player player) =>
        (player.Pools.ConvertSuppressionToSpellDodge || player.Pools.BaseSpellDodgeChance > 0)
        && GameServer.Core.World.RandomRolls.Chance(SpellDefences(player).Dodge, 100, player.IncomingHitRandom);

    // Devout of Garukhan's while-moving evasion and regeneration as finals, again when a walk starts or ends, for a
    // character with a while-moving stat. The client steps its pools from life/mana_recovery_per_minute and does not
    // derive them from the raw stats (re/recovery-timing.md), so the panel and that prediction follow the walk.
    static readonly uint[] WhileMovingInputs = [Stat.EvasionRatingPlusPctWhileMoving, Stat.ArmourPlusPctWhileStationary,
        Stat.LifeRegenerationPerMinuteWhileMoving, Stat.LifeRegenerationRatePerMinutePctWhileMoving,
        Stat.LifeRegenerationRatePerMinutePctWhileStationary, Stat.ManaRegenerationRatePlusPctWhileMoving,
        Stat.ManaRegenerationRatePlusPctWhileStationary];
    static readonly uint[] WhileMovingFinals = [Stat.PhysicalDamageReductionRating, Stat.PhysicalDamageReductionRatingPlusPct,
        Stat.EvasionRating, Stat.LifeRecoveryPerMinute,
        Stat.TotalLifeRecoveryPerMinuteFromRegeneration, Stat.ManaRecoveryPerMinute, Stat.TotalManaRecoveryPerMinuteFromRegeneration,
        Stat.EnergyShieldRecoveryPerMinute, Stat.TotalEnergyShieldRecoveryPerMinuteFromRegeneration];

    public static Task SendWhileMovingStats(Player player) =>
        !player.Pools.WhileMovingStats && !HasMovingConditionalPools(player) ? Task.CompletedTask : Send(player, [], null, atGate: () =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return null;
            EnsureConditionalItemPools(player);
            var stats = CharacterPlayerStats(player);
            // A row the stationary panel omits (no life regeneration) goes as 0, so the client stops predicting it.
            return PlayerStatsUpdateAtGate(player, [.. WhileMovingFinals.Select(n => (n)).OfType<uint>()
                .Select(k => (k, stats.GetValueOrDefault(k)))]);
        });

    // The evasion rating monster attacks roll against: the while-moving rating during a walk (Devout of Garukhan).
    public static int PlayerEvasionBase(Player player, double now)
    {
        EnsureConditionalItemPools(player);
        if (player.Pools.EvasionBasedOnWard) return WardDefenceRating(player);
        return player.Walk.Moving(now) && player.Pools.EvasionWhileMoving is int moving ? moving : player.Pools.Evasion;
    }

    // The death screen's buttons (C→S 0x54). Both hide the screen (0x55 with bit1) and give the player full life; "at
    // checkpoint" revives next to the area's activated waypoint, else at its arrival point (teleport 0x1b7, AreaLayout.Checkpoint),
    // "in town" in the character's last town (an area change;
    // in that town it is the same as the checkpoint).
    public static async Task Resurrect(Player player, bool inTown)
    {
        // The native button is hidden for HC, but a forged 0x54 must not revive the old character in its source league.
        if (player.Character.Hardcore || player.Character.HardcoreDeathRecorded) return;
        if (player.PlayerLife > 0) return;
        // A Labyrinth room has no checkpoint to revive at: a death there ends the run (LabyrinthDay), and "Resurrect in
        // Town" is the way out. A forged 0x54 must not revive the character inside the room either.
        if (!inTown && LabyrinthDay.DifficultyOf(player.Layout.Id) is not null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0054 resurrect at checkpoint refused: {player.Layout.Id} is a Labyrinth room");
            return;
        }
        bool checkpointBlocked = GameEvents.IsCheckpointResurrectBlocked(player);
        if (checkpointBlocked && !inTown) inTown = true;
        var moduleDestination = GameEvents.ResolveResurrectDestination(player, inTown);
        if (Interlocked.CompareExchange(ref player.Resurrecting, 1, 0) != 0) return;
        try
        {
            player.InvalidateIncomingHits();
            LeechOf(player).Clear(AreaTime(player));
            await ClearDeathDebuffs(player);
            // Clear aggro/target on monsters pursuing this player (and any unowned aggro when solo so nothing stays
            // stuck chasing the corpse after respawn).
            bool solo = player.Instance is null || player.Instance.Presence.PlayersExcept(player.Id).Length == 0;
            foreach (var m in player.Area.Monsters.Values)
            {
                if (ReferenceEquals(m.Target, player))
                {
                    m.Target = null;
                    m.Aggro = false;
                }
                else if (solo && m.Target is null)
                {
                    m.Aggro = false;
                }
            }
            PendingTransfer WithDeathRollback(PendingTransfer transfer)
            {
                var priorDone = transfer.Done;
                return transfer with
                {
                    Done = r =>
                    {
                        priorDone?.Invoke(r);
                        if (r.Ok || player.Closed) return;
                        player.PlayerLife = 0;
                        player.Frames.Area?.Life.Changed(player);
                        _ = Send(player, InstanceProtocol.DeathScreen(DeathScreenFlags(player),
                            (ushort)Math.Clamp(player.PlayerDeaths, 0, ushort.MaxValue)),
                            "0x0055 re-show death screen after failed resurrect transfer");
                    },
                };
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0054 resurrect {(inTown ? "in town" : "at checkpoint")}");
            if (moduleDestination is { } customDest)
            {
                await Send(player, InstanceProtocol.DeathScreen(0x02), "0x0055 hide the death screen");
                RestorePlayerOnResurrect(player);
                ClearOwnerAttacks(player);
                await GainFlaskCharges(player, int.MaxValue, "resurrected");
                if (customDest.Instance != 0 && await AreaInstances.Gone(player, customDest.Area, customDest.Instance))
                    customDest = MapDevices.IsMapArea(customDest.Area)
                        ? ExpiredMapFallbackTransfer(player)
                        : AreaInstances.RecreatedOnEntry(customDest.Area) ? customDest with { Instance = 0 } : new PendingTransfer(customDest.Area, 0, false);
                await ChangeArea(player, WithDeathRollback(customDest), "resurrect to module destination", allowWhileDead: true);
                if (player.PlayerLife > 0) await GameEvents.RunResurrected(player);
                return;
            }
            ushort townDest = player.Character.LastTown != 0
                ? WaypointCatalog.Areas.ParentTown(player.Layout.Hash) ?? player.Character.LastTown
                : (ushort)0;
            if (inTown && townDest != 0 && player.Layout.Hash != townDest)
            {
                await Send(player, InstanceProtocol.DeathScreen(0x02), "0x0055 hide the death screen");
                RestorePlayerOnResurrect(player);
                ClearOwnerAttacks(player);
                await GainFlaskCharges(player, int.MaxValue, "resurrected");
                // The new area's player object is created with full life.
                await ChangeArea(player, WithDeathRollback(new PendingTransfer(townDest, 0, false, AtSpawn: true)),
                    "resurrect in town", allowWhileDead: true);
                if (player.PlayerLife > 0) await GameEvents.RunResurrected(player);
                return;
            }
            if (!inTown && MapCheckpointExit(player) is { } exit)
            {
                await Send(player, InstanceProtocol.DeathScreen(0x02), "0x0055 hide the death screen");
                RestorePlayerOnResurrect(player);
                await GainFlaskCharges(player, int.MaxValue, "resurrected");
                // The instance the device recorded may be gone: an empty instance is gone six minutes after its last player
                // leaves, and Auth refuses that transfer ("instance N unavailable in this league"), which left the revived
                // player in the map with the death screen already hidden (live 2026-11-18, the Simulacrum). A town or a
                // hideout is remade at the same cells, so enter a new instance of it by its device, as the portal back does
                // (PortalsFeature.ReturnTransfer), and the run's portals follow there; any other area (the campaign map's
                // Crypt, a map's own device area) is generated anew, so the recorded device cell is not where anything stands
                // now and the player arrives at that area's own arrival point.
                if (exit.Instance != 0 && await AreaInstances.Gone(player, exit.Area, exit.Instance))
                    exit = MapDevices.IsMapArea(exit.Area)
                        ? ExpiredMapFallbackTransfer(player)
                        : AreaInstances.RecreatedOnEntry(exit.Area) ? exit with { Instance = 0 } : new PendingTransfer(exit.Area, 0, false);
                await ChangeArea(player, WithDeathRollback(exit),
                    "resurrect at checkpoint: out of the map, where it was entered from", allowWhileDead: true);
                if (player.PlayerLife > 0) await GameEvents.RunResurrected(player);
                return;
            }
            var (x, y, checkpointReason) = ResolveCheckpoint(player, inTown);
            // Hide the death screen and start the continuous blackout in one write while still dead, then revive and
            // teleport behind black right before FadeFromBlack starts so FadeController+0x24 never hits 0 mid-fade.
            await SendResurrectFade(player, (x, y));
            if (player.Closed || player.LeavingArea) return;
            RestorePlayerOnResurrect(player);
            player.Walk.Teleport(x, y, AreaTime(player));
            await StartResurrectGracePeriod(player);
            await GainFlaskCharges(player, int.MaxValue, "resurrected");
            // Revive first: a teleport sent while the player is dead left them where they died (live 2026-10-17).
            Note($"0x01b1 player revived with {player.PlayerLife} life");
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana}");
            SetStats(player, player.Id, [(Stat.HideMiniLifeBar, 0)]); Note("0x01b3 player hide_mini_life_bar = 0");
            // Death may have published false full-pool conditions while the player ticker kept its pre-death chance.
            // Publish the restored life/ES conditions explicitly even when that cached chance is unchanged.
            await SendCharacterStats(player, PlayerStatChange.Panel);
            // The official resurrect first: 0x1f1 with the alive flag clear, then is_dead 0 — the checkpoint resurrect
            // sends the alive-state row before the stats row, as the official respawn capture does.
            await SendWorldRecord(player, player.Id, InstanceProtocol.AliveState(player.Id, 0, dead: false),
                "0x01f1 resurrect: actor alive again, b=0");
            await SendWorldRecord(player, player.Id, InstanceEntities.StatsUpdate(player.Id, [(Stat.IsDead, 0)]),
                "0x01b3 player is_dead = 0");
            await SendWorldRecord(player, player.Id, InstanceProtocol.Teleport(player.Id, x, y, worldZ: InstanceProtocol.FollowTerrainZ),
                $"0x01b7 player to the checkpoint ({x}, {y}): {checkpointReason}");
            await GameEvents.RunResurrected(player);
        }
        finally { Volatile.Write(ref player.Resurrecting, 0); }
    }

    static void RestorePlayerOnResurrect(Player player)
    {
        ClearConsecratedGroundOnResurrect(player);
        player.PlayerLife = LifeCap(player);
        InitializePlayerEnergyShield(player);
        player.HitRecovery.Clear();
        player.Ward.SetMaximum(player.Pools.Ward); player.Ward.Restore();
        player.AuraDeathHandled = false;
        player.BossRecoveryHandled = false;
        player.PlayerMana = (uint)UnreservedMana(player);
        using (ProjectileMutation(player, advance: false))
            player.Area.Zones.Invalidate();
    }

    /// <summary>Safe fallback destination when an Atlas map parent instance has expired (never creates a free map).</summary>
    public static PendingTransfer ExpiredMapFallbackTransfer(Player player) =>
        HasPersonalHideout(player) && HomeHideout(player) is { } hideout
            ? new PendingTransfer(hideout.AreaHash16, 0, false, AtWaypoint: true)
            : new PendingTransfer(player.Character.LastTown != 0 ? player.Character.LastTown : AreaLayouts.LioneyesWatch, 0, false, AtSpawn: true);

    // "Resurrect at Checkpoint" in a map leaves it for where it was entered from, the map device's area (the hideout),
    // where its portals stand; "Resurrect in Town" still goes to the last town (the official servers, 3.30.0b; issue #1002). Null outside
    // maps (including campaign Vaal side areas): there the checkpoint is in the area.
    public static PendingTransfer? MapCheckpointExit(Player player)
    {
        if (MapRunOf(player) is { DirectEntry: true, ReturnTo: { } source })
            return new PendingTransfer(source.Area, source.Instance, false, ArriveAt: (source.X, source.Y));
        if (MapDevice.ForInstance(player) is { } map && (map.ReturnTo ?? map.Entrance) is { } origin)
        {
            if (AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash) && !MapDevices.IsMapArea(origin.Area))
                return null;
            return new PendingTransfer(origin.Area, origin.Instance, false, ArriveAt: (origin.X, origin.Y))
            {
                // A guest goes back to the run owner's hideout, not to one of its own: when that instance is gone Auth
                // keys a personal area on InstanceOwner (EnterPersonal), and without it the guest got a hideout of its own.
                InstanceOwner = HideoutCatalog.ByArea(origin.Area) is not null && !player.Character.Ssf ? map.Owner : null,
            };
        }
        return MapDevices.IsMapArea(player.Layout.Hash) ? ExpiredMapFallbackTransfer(player) : null;
    }

    /// <summary>The <c>Characters.dat</c> row used for this player's visual presentation (may differ from
    /// <see cref="Character.ClassRow"/> when a mod subscribes to <see cref="GameEvents.PlayerVisualClassRow"/>).
    /// Reads the cached area presentation row (<see cref="Player.ResolvedVisualClassRow"/>) once resolved so locked
    /// combat, projectile, and mirage paths never invoke mod callbacks under a lock.</summary>
    public static int VisualClassRow(Player player)
    {
        int cached = player.ResolvedVisualClassRow;
        if (cached >= 0) return cached;
        if (LevelUpdatesFor(player).Gate.IsHeldByCurrentThread || Monitor.IsEntered(player.Npcs)
            || Monitor.IsEntered(player.Auras) || Monitor.IsEntered(player.Character.QuestFlagsLock))
            return player.Character.ClassRow;
        return GameEvents.ResolvePlayerVisualClassRow(player);
    }

    /// <summary>The <c>Characters.dat</c> class info used for this player's visual presentation.</summary>
    public static SkillCatalog.ClassInfo VisualClassFor(Player player) =>
        SkillsFor(player).ClassFor(VisualClassRow(player));

    /// <summary>The player's animated-object (<c>.ao</c>) path for rendering and animation timing.</summary>
    public static string PlayerAnimatedObject(Player player) =>
        PlayerAnimatedObject(VisualClassFor(player));

    /// <summary>The player's animated-object (<c>.ao</c>) path derived from an already-resolved visual class.</summary>
    public static string PlayerAnimatedObject(SkillCatalog.ClassInfo visualClass) =>
        Environment.GetEnvironmentVariable("Game_PLAYER_AO") is { Length: > 0 } ao
            ? ao
            : visualClass.AnimatedObject;

    /// <summary>The packed class byte sent on the player entity (<c>PlayerClass +0x158</c>): matches
    /// <see cref="PackedClass"/> when unswapped, or the visual class's base <c>IntegerId</c> (ascendancy 0) when
    /// <see cref="GameEvents.PlayerVisualClassRow"/> overrides the visual class.</summary>
    public static byte PackedVisualClass(Player player) => PackedVisualClass(player, VisualClassRow(player));

    static byte PackedVisualClass(Player player, int visualRow)
    {
        if (visualRow == player.Character.ClassRow) return PackedClass(player);
        int id = SkillsFor(player).ClassFor(visualRow).IntegerId;
        return id is >= 0 and <= 6 ? CharacterClassByte.Encode((byte)id, 0) : PackedClass(player);
    }

    /// <summary>A transfer back into the player's current live instance at their current position (preserving instance
    /// state, portals, monsters, and loot; requires a live <see cref="Player.InstanceNumber"/>).</summary>
    public static PendingTransfer SameInstanceReload(Player player) =>
        new(player.Layout.Hash, player.InstanceNumber, false, ArriveAt: player.Walk.Position(AreaTime(player)))
        {
            InstanceOwner = player.InstanceOwner is { Length: > 0 } owner
                && !owner.StartsWith("guild:", StringComparison.OrdinalIgnoreCase)
                ? owner
                : null,
        };

    // The player in its class: the Characters.dat row's object type (Metadata/Characters/StrInt/StrInt for the Templar), model
    // (AOFile), class byte (IntegerId), attributes and unarmed attack; the name is the character's.
    public static PlayerObject PlayerForCreation(Player player) => PlayerForCreation(player, VisualClassRow(player));

    static PlayerObject PlayerForCreation(Player player, int visualRow)
    {
        var (layout, name, pools) = (player.Layout, player.Character.Name, player.Pools);
        // Keep the ticket's remaining Rage timers frozen while the destination loads (before 0x7d).
        RestoreRage(player);
        RestoreRampage(player);
        RestoreResourceEffects(player);
        RestoreVaalSouls(player);
        RestoreWardBreak(player);
        RestoreCooldownTriggers(player);
        player.Ward.SetMaximum(player.Pools.Ward);
        pools = player.Pools;
        var stats = CharacterPlayerStatsSnapshot(player, out _, out var panelSources, capturePanelSources: true);
        var characterInputs = new Dictionary<uint, int>(stats);
        // The equipped weapon's attack with its own local mods (WeaponFor), as SendSkills sends it after an equipment change:
        // before, every area started with the class's unarmed attack, so a weapon's added damage and attack speed showed only
        // after taking it off and putting it back. After the stats, which mark the inactive items WeaponFor skips.
        var weapon = WeaponFor(player);
        AddClientCosmeticStats(player, stats);
        var statList = stats.Select(kv => (kv.Key, kv.Value)).ToList();
        var weaponStats = WeaponStats(player, weapon, stats);
        // The new player object starts with exactly these (PlayerStatsWithCleared clears from here).
        if (player.CanPublishToArea) player.Area.Stats.CreatedForPlayer(player, [.. statList, .. weaponStats]);
        int reservedMana = ReservedMana(player);
        _ = ReservedLife(player); // Reconcile the usable cap before snapshotting current life.
        var lifeWire = ReservedLifeWire(player);
        var manaWire = ReservedManaWire(player);
        bool washedUp = player.ArriveAt is null && player.CameFrom is null && !player.ArriveAtWaypoint
            && TutorialObjects.ShouldStartWashedUp(layout.Id, ItemsOf(player).StartWeapon is not null,
                () => CharacterSaves.Load(CharacterName(player))?.Tutorial);
        int[] leagueBits;
        HashSet<int> leagueSet;
        lock (player.Character.LeagueQuestFlags)
        {
            leagueSet = [.. player.Character.LeagueQuestFlags];
            leagueBits = [.. Quests.League.Bits(player.Character.LeagueQuestFlags)];
        }
        int[] unlockBits = ComputePlayerRaw9Bits(
            player,
            leagueSet,
            Quests.Rows(player.Character.QuestFlagsSnapshot()).ToHashSet(),
            Saves.IsOpen ? PersonalStashOf(player).InvitedHideoutNpcs() : null);
        RefreshAreaHideoutProjections(player);
        var visualCls = SkillsFor(player).ClassFor(visualRow);
        var playerObject = new PlayerObject(string.IsNullOrEmpty(name) ? "Exile" : name,
            ClassIndex: PackedVisualClass(player, visualRow),
            GridX: layout.SpawnX, GridY: layout.SpawnY,
            Life: player.PlayerLife, EnergyShield: player.EnergyShield.Current,
            Mana: (uint)Math.Min(player.PlayerMana, (uint)Math.Max(0, (int)pools.Mana - reservedMana)),
            ManaReserved: manaWire.Flat,
            LifeReserved: lifeWire.Flat,
            Experience: player.Character.Experience,
            AnimatedObject: WornMorph(player)?.Model ?? PlayerAnimatedObject(visualCls),
            Skills: [.. PlayerDefaultSkills(player, weaponStats, stats), .. GemSkills(player, [.. weaponStats, .. statList], characterInputs, panelSources!), .. GameEvents.ExtraSkills(player)], Stats: [.. weaponStats, .. statList],
            Equipped: Looks(player, PlayerInventories.For(string.IsNullOrEmpty(name) ? "Exile" : name, ItemsFor(player))),
            QuestFlags: PlayerQuestFlags(player), Hideout: HomeHideout(player)?.Hash16 ?? 0, Hideout2: GameEvents.ResolveGuildHideoutHash(player) ?? 0, LeagueQuestFlags: leagueBits,
            Portrait: WornPortrait(player), PortraitFrame: player.Character.PortraitFrame)
        {
            HideoutUnlockBits = unlockBits,
            LifeReservedBp = lifeWire.PercentBp,
            ManaReservedBp = manaWire.PercentBp,
            // Ground labels compare the WorldItem's owner with this key.
            AllocationKey = player.Id,
            // A worn morph's animation set (WornMorph: the Goblin Shaman Skin in a town or hideout).
            ActorFile = WornMorph(player)?.Actor,
            // The saved Pantheon gods (campaign/pantheon.md §5): the Player component's two bytes.
            PantheonMajor = PantheonCatalog.Default.Wire(player.Character.PantheonMajor),
            PantheonMinor = PantheonCatalog.Default.Wire(player.Character.PantheonMinor),
            Descendancy = player.Character.DescendancyRow,
            WashedUp = washedUp,
            Rotation = washedUp ? layout.SpawnRotation : 0,
            ObjectFlags = 0x02,
            LifeFlags = 1,
            StatsTrailingFloat = 3.0f,
            StatsTrailingFlag = 1,
        };
        RefreshVaalSouls(player);
        return playerObject with { Souls = player.VaalSouls.Read() };
    }

    public static async Task SendPlayer(Player player)
    {
        player.Area.Buffs.BeforePlayerCreate(player);
        RestoreFortification(player);
        PrepareHideoutWaypoint(player);
        PrepareKaruiBridgeGates(player);
        OlmecsSanctum.ConfigureRoutes(player);
        PrepareMapTrialReturn(player);
        PrepareCampaignTransitions(player);
        DepravedTrinity.ConfigureRoutes(player);
        var (layout, name) = (player.Layout, player.Character.Name);
        const string creationLabel = "0x02bb create current player";
        var creates = new Dictionary<byte[], uint>();
        byte[] Create(uint id, uint type, byte[] blob, bool awake = false)
        {
            if (awake && blob.Length > 0 && (blob[0] & 0x02) == 0)
            {
                blob = blob.ToArray();
                blob[0] |= 0x02;
            }
            var bytes = InstanceEntities.CreateObject(id, type, blob);
            creates.Add(bytes, id);
            return bytes;
        }
        var messages = new List<(string Name, byte[] Bytes)>
        {
            ("0x01f6 campaign hideout unlocks", InstanceMicrotransactions.HideoutUnlocks(
                GameEvents.OwnedHideouts.Any
                    ? GameEvents.HideoutsOwnedBy(player, [.. AccountCampaignHideoutRows(player).Select(row => (byte)row)])
                        .Where(row => row < 128).Select(row => (int)row)
                    : AccountCampaignHideoutRows(player))),
            ("0x0022 local player 0x1000", InstanceEntities.SetLocalPlayer(player.Id)),
        };
        // "You have entered {0}." (BackendErrors EnteredArea, the area's WorldAreas row in slot 7): retail sends it in
        // the entering batch before the local 0x02bb create on every instance connection (town and hideout included).
        if (ClientTables.TableOrNull("WorldAreas")?.First("Id", player.Layout.Id) is { } enteredArea)
            messages.Add(($"0x0018 You have entered {player.Layout.Id} (WorldAreas row {enteredArea.Index})",
                InstanceProtocol.EnteredAreaMessage(enteredArea.Index)));
        messages.Add((creationLabel, []));
        // Enumerating the Atlas restore updates the Map Device slot flags. Build it before the
        // inventory restrictions, but keep the presets and progress after inventories on the wire.
        var atlasMessages = AtlasPresetMessages(player, "player").ToList();
        if (RestoreAtlasRequirements is { } restore) await restore(player);
        if (ExtraPlayerMessages is { } extra)
            atlasMessages.AddRange(extra(player));
        // The player's inventories (id = row + 1), needed by UI built on entering (flask bar → row 11), with the character's items.
        var items = PlayerInventories.For(string.IsNullOrEmpty(name) ? "Exile" : name, ItemsFor(player));
        if (ItemsFor(player).Error is not null) Console.WriteLine($"[gateway] items: {ItemsFor(player).Error}");
        (uint Left, uint Top, uint Right, uint Bottom)? mapDeviceBlocked;
        lock (player.Character.LeagueQuestFlags)
            mapDeviceBlocked =
                player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked6thMapDeviceSlot) ? null
                : player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked5thMapDeviceSlot) ? (2u, 1u, 3u, 2u)
                : (2u, 0u, 3u, 2u);
        foreach (var row in InstanceInventories.PlayerDefaults)
        {
            var slot = GameEvents.ResolveInventorySlot(player, PlayerInventories.SlotFor(row.Row));
            var inside = GameEvents.ResolveInventoryItems(player, slot.Row) ?? items.Items(slot.Row);
            uint invId = PlayerInventories.InventoryId(slot.Row);
            byte flags = slot.Flags;
            bool removeOnly = slot.Row is 114 or PlayerInventories.AnimatedGuardianEquipment
                || (slot.Row == PlayerInventories.ExpandedInventory && ExpandedInventoryMode(player) == 2);
            // Retail sends 0x61 (SingleItem|NotWritable|SkipScans) on inactive weapon-swap rows (14/15) and 0x60 on
            // AnimatedGuardianEquipment (row 24), plus 0x20 on remove-only inventories (3.30 capture).
            if (slot.Row is PlayerInventories.Weapon2 or PlayerInventories.Offhand2 or PlayerInventories.AnimatedGuardianEquipment)
                flags |= InstanceInventories.FlagNotWritable | InstanceInventories.FlagSkipScans;
            else if (removeOnly)
                flags |= InstanceInventories.FlagNotWritable;
            messages.Add(($"0x00c0 inventory {invId} row {slot.Row}" + (inside.Count > 0 ? $" items {inside.Count}" : ""),
                InstanceInventories.AddInventory(invId, slot, items: inside, flags: flags)));
            if (removeOnly)
                messages.Add(($"0x00c2 inventory {invId} row {slot.Row} remove-only",
                    InstanceInventories.InventoryPermissions(invId, notWritable: true, skipScans: slot.Row == PlayerInventories.AnimatedGuardianEquipment)));
            if (mapDeviceBlocked is var (bl, bt, br, bb)
                && slot.Row is PlayerInventories.MapDevice or PlayerInventories.MemoryLineMaps
                && !inside.Any(i => i.X >= bl && i.X < br && i.Y >= bt && i.Y < bb))
                messages.Add(($"0x00bf inventory {invId} row {slot.Row} blocked rect ({bl},{bt},{br},{bb})",
                    InstanceItems.InventoryChange(invId, items.NextRevision(slot.Row), [], [], 0, mapDeviceBlocked)));
        }
        messages.AddRange(atlasMessages);
        messages.AddRange(GameEvents.RunBeforeEnterMessages(player));
        foreach (var (owner, run) in GameEvents.BeforeEnterObject.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(GameEvents.BeforeEnterObject), () =>
            {
                if (run(player) is { } obj)
                    messages.Add(($"0x02bb create {obj.Type} 0x{obj.Id:x} at ({obj.Object.GridX}, {obj.Object.GridY})",
                        Create(obj.Id, InstanceEntities.ObjectTypeHash(obj.Type), obj.Object.Blob())));
            });
        var (passives, passivesLabel) = PassivesMessage(player);
        messages.Add((passivesLabel, passives));
        // Hydrate HUD/state packets before 0x0021 EnterArea so the UI opens populated on frame 0, matching retail.
        if (WaypointCatalog.Areas.Entries.Count > 0)
        {
            if (WaypointCatalog.Areas.Find(layout.Hash) is { } townWp
                && (townWp.IsTown || townWp.Id == WaypointCatalog.LabyrinthPlaza)
                && !HardcoreProgressBlocked(player))
            {
                bool added;
                lock (player.Character.Waypoints) added = player.Character.Waypoints.Add(townWp.Id);
                if (added) CharacterSaves.AddWaypoints(CharacterName(player), [townWp.Id]);
            }
            var entries = WaypointCatalog.Areas.Entries;
            List<int> wpBits;
            lock (player.Character.Waypoints) wpBits = [.. Enumerable.Range(0, entries.Count)
                .Where(i => player.Character.Waypoints.Contains(entries[i].Id))];
            messages.Add(($"0x004c waypoints: {wpBits.Count} activated (entering)", InstanceWaypoints.Waypoints(wpBits)));
        }
        uint entryGold = PersonalStashOf(player).Gold;
        messages.Add(($"0x02aa gold: {entryGold} (account, {player.Character.League ?? "Standard"})", InstanceEntities.Gold(entryGold)));
        var wornMtx = WornCosmetics(player);
        var mtxSkills = SkillSlots(player);
        var mtxExtras = ExtraCosmetics(player);
        byte mtxFlags = CosmeticDisplayFlags(player);
        messages.Add(($"0x01f3 worn cosmetics (entering): {wornMtx.Count} worn, {mtxSkills.Count} skill(s)",
            InstanceMicrotransactions.Purchased([], wornMtx, mtxSkills, mtxExtras, mtxFlags)));
        if (SkillBarRecord(player) is { Length: > 0 } entrySkillBar)
            messages.Add(("0x0053 current skill bar", entrySkillBar));
        // The map overlay's "X monsters remain" only applies to combat/map areas; towns, hideouts and non-combat hubs
        // never create a visible "0 monsters remain" state. High counts clamp to 51 ("More than 50 monsters remain").
        if (!IsNonCombatHub(player))
        {
            int initialRemaining = player.Instance.World.Populated
                ? Math.Min(InstanceProtocol.MonstersRemainingMoreThan50, LivingMonstersLocked(player))
                : InstanceProtocol.MonstersRemainingMoreThan50;
            player.SentMonstersRemaining = initialRemaining;
            messages.Add(($"0x01a0 monsters remaining {initialRemaining} (pre-enter)", InstanceProtocol.MonstersRemaining(initialRemaining)));
        }
        // Area transitions. Like the player they are queued by the world, awake on creation (0x02), and activated by 0x21.
        foreach (var (id, transition) in layout.AreaTransitions.Where(t => TransitionShown(player, t.Id, t.Transition)))
        {
            lock (player.Connection.ShownTransitions) player.Connection.ShownTransitions.Add(id);
            messages.Add(($"0x02bb create area transition 0x{id:x} {transition}",
                Create(id, InstanceEntities.ObjectTypeHash(transition.Type), global::VaalSideAreas.TransitionBlob(player, transition),
                    awake: AreaTransitionCreateAwake(transition))));
        }
        foreach (var (id, effect) in layout.Effects)
            messages.Add(($"0x02bb create transition effect 0x{id:x} {effect}",
                Create(id, InstanceEntities.ObjectTypeHash(effect.Type), effect.Blob(TransitionEffectInitialState(player, id, effect)), awake: true)));
        var waypoint = InstanceEvents.RunAreaWaypoint(player, layout.Waypoint);
        if (waypoint is not null)
            messages.Add(($"0x02bb create waypoint 0x{WaypointCatalog.ObjectId:x} {waypoint}",
                Create(WaypointCatalog.ObjectId, InstanceEntities.ObjectTypeHash(waypoint.Type), waypoint.Blob(), awake: true)));
        if (Environment.GetEnvironmentVariable("Game_GATEWAY_ENTER") == "1")
        {
            var tabs = PersonalStashOf(player).Records((int)StashSelectAffinity);
            bool secondSet = PlayerInventories.For(string.IsNullOrEmpty(name) ? "Exile" : name, ItemsFor(player)).WeaponSet == 1;
            bool ownHideout = OwnHideout(player);
            // Personal merchant tabs in 0x0021 are only for the character's own hideout; towns, combat maps and visited
            // hideouts keep merchant tabs on manager 1.
            var tradeTabs = ownHideout && !player.Character.Ssf ? TradeStashOf(player).Records(null) : null;
            bool hasOpenPortals = ownHideout && MapDevice.AtEntrance(layout.Hash, player.InstanceNumber) is { Left.Count: > 0 };
            uint lockerAffinities = PersonalStashOf(player).LockerAffinities;
            messages.Add(($"0x0021 enter area, {tabs.Count} stash tab(s), {tradeTabs?.Count ?? 0} trade tab(s), last {PersonalStashOf(player).LastTab}, weapon set {(secondSet ? 2 : 1)}, frame {FrameMs} ms{(ownHideout ? ", own hideout" : "")}{(lockerAffinities != 0 ? $", locker affinities 0x{lockerAffinities:x}" : "")}",
                InstanceProtocol.EnterArea(tabs, secondSet, FrameMs, tradeTabs, ownHideout, lockerAffinities,
                    hideoutPermissions: InstanceProtocol.EnterAreaDefaultHideoutPermissions,
                    hideoutEditable: ownHideout,
                    paused: player.Paused,
                    hasOpenPortals: hasOpenPortals,
                    tailBits: mtxFlags)));
            // Published through InstancePlayers so solo entries send (100, 1, 0) without a party-change chat line.
            messages.Add(("0x0231 party modifiers", []));
            messages.AddRange(GameEvents.RunEnterMessages(player));
            // The contents of every stash tab with currency in it (stackable items), as 0xc7 would send them (0xc0, no 0xc8:
            // the panel is not open). The client checks a shop price against the currency it knows of, the inventory's and
            // the loaded stash tabs' (3.29 vendors take it from the stash): without this a price was red, and no 0x88 came,
            // until the stash had been opened in that area (live 2026-10-23, Nessa in the hideout). Shop prices are in
            // currency (class StackableCurrency), which only a currency tab or a grid tab can hold: every other loaded tab
            // made each stash open slower by its item count (a full divination tab alone is 470 items, fragments 255), and
            // those tabs still load when the panel shows them (0xc7).
            // In combat the quick-use buttons also scan loaded tabs, offering inaccessible stash stacks on
            // strongboxes and monoliths. Only shop hubs need these inventories before the stash opens.
            if (IsNonCombatHub(player))
            {
                var personal = PersonalStashOf(player);
                for (int t = 0; t < personal.Count; t++)
                {
                    if (!personal.IsShownTab(t)) continue;
                    var (slot, inside) = personal.Inventory(t);
                    if (!PreloadsForPrices(personal.TabType(t), inside, ItemsFor(player)) || !player.Connection.StashTabsSent.Add(t)) continue;
                    player.Connection.StashTabsPreloadedOnly.Add(t);
                    messages.Add(($"0x00c0 stash tab {t} inventory {personal.InventoryOf(t)}: {inside.Count} item(s) (currency for shop prices)",
                        InstanceInventories.AddInventory(personal.InventoryOf(t), slot, 0, inside,
                            flags: (byte)(slot.Flags | InstanceInventories.FlagAccount))));
                }
            }
            // The attributes once more as a stats update. UI built on entering caches them (0x141e869c0 reads the Stats
            // component's getter); live 2026-10-18 the cache held 0 while the getter returned 14/14/32.
            messages.Add(("0x01b3 class attributes", []));
        }
        // Every connecting player receives its own bootstrap player, transitions, effects and waypoint before 0x0021;
        // mark them as this player's view so they are never recorded in Area.Objects and replayed to later joiners.
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        IReadOnlyList<GrantedSkill> overflowSkills = [];
        try
        {
            foreach (var (label, bytes) in messages)
                if (label == creationLabel)
                {
                    int cachedRow = player.ResolvedVisualClassRow;
                    int visualRow = cachedRow >= 0
                        ? cachedRow
                        : GameEvents.RefreshPlayerVisualClassRow(player);
                    uint visualType = InstanceEntities.ObjectTypeHash(SkillsFor(player).ClassFor(visualRow).ObjectType);
                    bool createdPlayer = await SendWorldCreate(player, player.Id, () =>
                    {
                        if (!player.CanPublishToArea || player.RageRetired) return null;
                        ReconcileOwnAuras(player, validateSkills: true);
                        var raw = PlayerForCreation(player, visualRow);
                        var (fitted, overflow) = raw.FitSkillList(out byte[] fittedBlob);
                        if (!player.Area.Buffs.TryResetForCreation(player)) return null;
                        overflowSkills = overflow;
                        player.PeerType = visualType;
                        player.PeerTemplate = fitted;
                        player.ClientSkillIds = [.. raw.Skills!.Select(s => s.Id)];
                        player.SentVaalSouls.Clear();
                        foreach (var budget in fitted.Souls ?? [])
                            player.SentVaalSouls.Add(budget.ActiveSkillsRow, budget);
                        PresentCarriedEnduringCry(player);
                        PresentCooldownTriggersLocked(player);
                        player.LeechDisplay.Clear();
                        player.PetrifiedBlood.PresentedLossBuff = 0;
                        player.PetrifiedBlood.SentLossPerMinute = 0;
                        player.PetrifiedBlood.SentLossExpiry = 0;
                        player.AuraStatsDirty = false;
                        player.Connection.PlayerObjectCreated = true;
                        RecordPlayerSkills(player, raw.Skills!);
                        return InstanceEntities.CreateObject(player.Id, visualType, fittedBlob);
                    }, label);
                    if (!createdPlayer) return;
                    if (overflowSkills.Count > 0)
                        await SendWorldRecords(player, player.Id,
                            () => InstanceEntities.PlayerSkillsChangeBatches(player.Id, overflowSkills, [],
                                canDetonateMines: CanDetonateMines(player)),
                            $"0x02bc overflow player skills ({overflowSkills.Count})");
                }
                else if (label == "0x01b3 class attributes")
                    await SendPlayerStatSnapshot(player,
                        () => PublishPlayerStats(player), label);
                else if (label == "0x0231 party modifiers")
                {
                    int partySize = Math.Max(1, player.PartySize);
                    if (player.Connection.Outbox is not null) await Program.SendPartyModifiers(player, 0);
                    else await Send(player, InstanceSocial.PartyModifiers((ushort)(100 * partySize), (byte)partySize, 0),
                        $"0x0231 party modifiers: {partySize} player(s)");
                }
                else if (creates.TryGetValue(bytes, out uint created))
                    await SendWorldCreate(player, created, bytes, label);
                else await Send(player, bytes, label);
        }
        finally { Program.ViewOf.Value = previousView; }
        // An area change creates a new player object, so the running auras' buffs must be put on it again.
        await SendOwnAuraChanges(player, replay: true);
        await SendPhysicalAegis(player);
        await SendElementalAegis(player);
        await SendUnhinged(player);
        await SendAvatarOfFire(player);
        await SendHerEmbrace(player);
        await SendElusive(player);
        if (player.PeerTemplate is { WashedUp: true })
            CharacterSaves.ChangeTutorial(CharacterName(player), tutorial => tutorial with { WakeUpShown = true });
    }
}
