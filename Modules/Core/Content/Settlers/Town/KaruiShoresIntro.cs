using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using G = global::Game;

namespace GameServer.Modules.Settlers.Town;

/// <summary>
/// Karui Shores intro, Act 11 Settlers quests (<c>Quest</c> 196 <c>settlers_tutorial</c> and 197 <c>settlers_mining</c>),
/// Johan &amp; Faustus Hideout invitations, and the <c>0x1d</c> header's <c>VillageRules</c> (<c>0x9b</c>) + village sync
/// globally across all zones (towns, hideouts, maps, Delve, Menagerie, Monastery).
/// </summary>
public static class KaruiShoresIntro
{
    public const string KaruiShoresAreaId = "2_11_endgame_town";
    public const string KingsmarchAreaId = KingsmarchHubWorld.AreaId;

    // NPC metadata Ids
    public const string NpcPrefix = "Metadata/NPC/League/Kalguur/";
    public const string NpcJohanKingsmarch = NpcPrefix + "VillageMayor";
    public const string NpcJohanTown = NpcPrefix + "VillageMayorTown";
    public const string NpcJohanHideout = NpcPrefix + "VillageMayorHideout";
    public const string NpcFaustusKingsmarch = NpcPrefix + "VillageFaustus";
    public const string NpcFaustusTown = NpcPrefix + "VillageFaustusTown";
    public const string NpcFaustusHideout = NpcPrefix + "VillageFaustusHideout";

    // QuestFlags.dat Ids (3.29.3c verified from client.db)
    public const string QfIsKingsmarchArea = "IsKingsmarchArea";          // 3229
    public const string QfIsMapOwner = "IsMapOwner";                      // 2020
    public const string QfJohanIntroTownSeen = "JohanIntroTownSeen";      // 3233
    public const string QfMetJohan = "Met-Johan";                         // 3271
    public const string QfMetFaustusVillage = "Met-FaustusVillage";       // 3274

    // LeagueQuestFlags IDs (1-based client IDs verified from NPCTalk & QuestStates 196/197)
    public const int LqfKingsmarchUnlocked = 608;          // VillageKingsmarchUnlocked
    public const int LqfDiscoverStrangeOres = 609;         // VillageDiscoverStrangeOres
    public const int LqfClearedStrangeOre = 610;           // Ore cleared for prospectors
    public const int LqfAssignedMiner = 611;               // Mining worker assigned
    public const int LqfMiningEstablished = 613;           // Mining unlocked
    public const int LqfSmeltingDannig = 619;              // VillageKingsmarchSmeltingDannig
    public const int LqfFarmingTalkNpc = 623;              // VillageKingsmarchFarmingTalkNPC
    public const int LqfRogIntroSeen = 627;                // Rog intro seen
    public const int LqfIslaIntroSeen = 630;               // Isla intro seen
    public const int LqfTujenIntroSeen = 335;              // Tujen intro seen
    public const int LqfTalkInvest = 334;                  // VillageTalkInvest (Manage Town + noticeboards)
    public const int LqfJohanTownIntro = 685;              // Karui Shores Johan intro seen
    public const int LqfFaustusMetInTown = 683;            // VillageFaustusMet (town/hideout/exchange)
    public const int LqfFaustusMet = 686;                  // VillageFaustusMetInKingsmarch
    public const int LqfJohanKingsmarchIntro = 689;        // Kingsmarch Johan intro seen
    public const int LqfJohanFaustusTalk = 88;
    public const int LqfJohanRaulfTalk = 95;
    public const int LqfRaulfIntro = 108;
    public const int LqfRecruitmentEstablished = 131;
    public const int LqfMiningQuestComplete = 717;
    public const int LqfSmeltingUnlocked = 1364;
    public const int LqfFarmingUnlocked = 1375;
    public const int LqfShippingUnlocked = 1386;
    public const int LqfDisenchantingUnlocked = 1397;
    public const int LqfMappingUnlocked = 1408;
    public const int LqfRecombinatorBaseUnlocked = 1419;
    public const int LqfTownUpgradesBase = 1427;
    public const int LqfRecruitHired = 1434;
    public const int LqfGoldDeposited = 1436;
    public const int LqfTutorialComplete = 1440;
    public const int LqfMappingTalkIsla = 1577;            // VillageKingsmarchMappingTalkIsla
    public const int LqfRecombinatorUnlocked = 1578;       // VillageKingsmarchRecombinatorUnlocked
    // QuestStates 198..202 use these mid-quest flags on the activity step. Johan's dialogue rows 3616..3620
    // require 617/621/625/628/631 respectively AND exclude the final 732/876/878/368/345, so a completed quest
    // stops offering that reward. QuestRewardOffers 124..128 grant those final flags (not the rows above).
    public const int LqfShipmentDispatched = 615;
    public const int LqfShippingRewardsClaimed = 617;
    public const int LqfBarSmelted = 621;
    public const int LqfFarmCropsAssigned = 625;
    public const int LqfItemDisenchanted = 628;
    public const int LqfRunnerMapCompleted = 631;

    /// <summary>All 3.29 core pre-unlocked Kingsmarch infrastructure &amp; interactable league quest flags.</summary>
    static readonly int[] KingsmarchCoreLeagueFlags =
    [
        LqfKingsmarchUnlocked,
        LqfJohanTownIntro,
        LqfFaustusMetInTown,
        LqfFaustusMet,
        LqfJohanKingsmarchIntro,
        LqfJohanFaustusTalk,
        LqfJohanRaulfTalk,
        LqfRaulfIntro,
        LqfRecruitmentEstablished,
        LqfRecruitHired, // Required client-side by VillageRecruiter.ot (per_player_league_flag_state_visible_1) so Raulf is targetable before the first hire (#1733).
        LqfMiningEstablished,
        LqfSmeltingUnlocked,
        LqfFarmingUnlocked,
        LqfShippingUnlocked,
        LqfDisenchantingUnlocked,
        LqfMappingUnlocked,
        LqfRecombinatorBaseUnlocked,
        LqfTownUpgradesBase,
        LqfTalkInvest,
        LqfSmeltingDannig,
        LqfFarmingTalkNpc,
        LqfTujenIntroSeen,
        LqfRogIntroSeen,
        LqfIslaIntroSeen,
        LqfMappingTalkIsla,
        LqfRecombinatorUnlocked,
    ];

    static readonly string[] KingsmarchAreaFlags = [QfIsKingsmarchArea, QfIsMapOwner];
    static readonly string[] NoAreaFlags = [];

    sealed class TickAccumulator
    {
        public double Seconds;
        public double Elapsed;
        public double NextHubCalloutAt;
        public bool FaustusNearbyPlayed;
    }
    static readonly ConditionalWeakTable<Player, TickAccumulator> TickAccumulators = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<TownScope, bool> KnownActiveTowns = new();

    public static void ResetCaches() => KnownActiveTowns.Clear();

    public static bool IsVillageHubArea(Player player) =>
        player.Layout.Id.Equals(KingsmarchAreaId, StringComparison.OrdinalIgnoreCase)
        || player.Layout.Id.Equals(KaruiShoresAreaId, StringComparison.OrdinalIgnoreCase)
        || HideoutCatalog.ByArea(player.Layout.Hash) is not null;

    /// <summary>Retail attaches <c>VillageRules</c> (row 155, <c>0x9b</c>) in <c>0x001d</c> globally across all zones
    /// (towns, hideouts, maps, Delve, Menagerie, Monastery) so live Kingsmarch town state and toasts work everywhere.</summary>
    public static bool NeedsVillageRuleset(Player player) => true;

    /// <summary>Whether entering/ticking/leaving this area should load and sync the Kingsmarch settlement.
    /// Always true in hub areas (Kingsmarch, Karui Shores, Hideout); elsewhere true only once Settlers is unlocked or
    /// a saved village row already exists so fresh Act 1 accounts never create premature DB rows or spam <c>0x02c9</c>.</summary>
    static bool ShouldSyncVillage(Player player)
    {
        var scope = VillageTownService.ScopeOf(player);
        if (IsVillageHubArea(player))
        {
            KnownActiveTowns[scope] = true;
            return true;
        }
        if (player.Character.LeagueQuestFlags.Contains(LqfKingsmarchUnlocked)
            || player.Character.LeagueQuestFlags.Contains(LqfJohanTownIntro))
        {
            KnownActiveTowns[scope] = true;
            return true;
        }
        if (KnownActiveTowns.TryGetValue(scope, out bool active)) return active;
        if (!Saves.IsOpen) return false;
        var (account, league) = VillageStore.ScopeOf(player);
        bool exists = VillageStore.Load(account, league) is not null;
        KnownActiveTowns[scope] = exists;
        return exists;
    }

    /// <summary>Area-local quest flags granted in Kingsmarch (<c>IsKingsmarchArea</c> + <c>IsMapOwner</c>).</summary>
    public static IReadOnlyList<string> AreaQuestFlags(Player player) =>
        KingsmarchHubWorld.IsKingsmarch(player) ? KingsmarchAreaFlags : NoAreaFlags;

    /// <summary>All Kalguur / Kingsmarch NPCs evaluate and set their <c>LeagueQuestFlags</c> columns.</summary>
    public static bool UsesNpcLeagueFlags(Player player, NpcCatalog.Npc npc) =>
        npc.Id.StartsWith(NpcPrefix, StringComparison.Ordinal);

    /// <summary>On entering a hub or any zone for an account with an existing village: ensure 3.29 flags (when unlocked),
    /// run offline catch-up, and sync full village state.</summary>
    public static async Task OnPlayerEnteredAsync(Player player)
    {
        if (!ShouldSyncVillage(player)) return;
        VillageTownService.TrackPlayer(player);
        VillageGoldLedger.ReconcilePendingIfNeeded(player);
        // Expand legacy single-item queues before applying funded offline time.
        Operations.OperationsSubsystem.Disenchanting.ReconcileQueue(player);

        if (KingsmarchHubWorld.IsKingsmarch(player))
        {
            await EnsureKingsmarchUnlockedFlagsAsync(player);
            await KingsmarchHubWorld.OnPlayerEnteredAsync(player);
            await KingsmarchHubWorld.SyncKingsmarchNpcsAsync(player);
            var state = VillageTownService.GetState(player);
            lock (state.Gate)
            {
                if (!state.TutorialFlags.HasFlag(VillageTutorialFlags.KingsmarchVisited))
                {
                    state.TutorialFlags |= VillageTutorialFlags.KingsmarchVisited;
                    VillageTownService.SaveLocked(state);
                }
            }
        }
        else
        {
            // Keep Johan's Karui Shores "Introduction" (NPCTalk 3632, hidden if 685 or 608 is set) visible on first visit;
            // only sync baseline access flags once the player has heard Johan's intro or visited Kingsmarch.
            var state = VillageTownService.GetState(player);
            bool unlocked;
            lock (state.Gate)
            {
                unlocked = state.TutorialFlags.HasFlag(VillageTutorialFlags.JohanIntroDone)
                    || state.TutorialFlags.HasFlag(VillageTutorialFlags.KingsmarchVisited);
            }
            if (unlocked)
                await EnsureBaselineAccessFlagsAsync(player);
        }

        await VillageTownService.SyncFullAsync(player);
        await ReconcileProductionQuestProgressAsync(player);
    }

    /// <summary>Handles <c>InviteToHideout</c>, Johan/Faustus intro flags, and pre-open village state sync on NPC options.</summary>
    public static async Task<bool> OnNpcOptionAsync(NpcOption option)
    {
        var player = option.Player;
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.GetValueOrDefault(player.TalkingTo);
        if (npc is null || !npc.Npc.Id.StartsWith(NpcPrefix, StringComparison.Ordinal))
            return false;

        // Handle "Invite to Hideout" for Johan and Faustus.
        if (option.Category == "InviteToHideout")
        {
            if (npc.Npc.Id is NpcJohanTown or NpcJohanKingsmarch)
            {
                if (HardcoreProgressBlocked(player)) return true;
                var state = VillageTownService.GetState(player);
                lock (state.Gate)
                {
                    state.TutorialFlags |= VillageTutorialFlags.JohanInvitedToHideout;
                    VillageTownService.SaveLocked(state);
                }
                await G.InviteHideoutNpcAsync(player, NpcJohanHideout, LqfKingsmarchUnlocked);
                await G.SetQuestFlags(player, [QfMetJohan]);
                await Program.Send(player, InstanceChat.ChatLine("Johan, the King's Hand has been invited to your Hideout."),
                    "0x0017 Johan invited to hideout");
                if (option.HasText)
                    await WorldOf(player).NpcSay(option.Npc, option.Option, option.Index, option.Row);
                else
                    await WorldOf(player).NpcClose("0x0084 Johan invite to hideout complete");
                return true;
            }
            if (npc.Npc.Id is NpcFaustusTown or NpcFaustusKingsmarch)
            {
                if (HardcoreProgressBlocked(player)) return true;
                var state = VillageTownService.GetState(player);
                lock (state.Gate)
                {
                    state.TutorialFlags |= VillageTutorialFlags.FaustusInvitedToHideout;
                    VillageTownService.SaveLocked(state);
                }
                await G.InviteHideoutNpcAsync(player, NpcFaustusHideout, [LqfFaustusMetInTown, LqfFaustusMet]);
                await G.SetQuestFlags(player, [QfMetFaustusVillage]);
                await Program.Send(player, InstanceChat.ChatLine("Faustus has been invited to your Hideout."),
                    "0x0017 Faustus invited to hideout");
                if (option.HasText)
                    await WorldOf(player).NpcSay(option.Npc, option.Option, option.Index, option.Row);
                else
                    await WorldOf(player).NpcClose("0x0084 Faustus invite to hideout complete");
                return true;
            }
        }

        // Karui Shores & Kingsmarch intro quest flags for Johan & Faustus.
        if (npc.Npc.Id == NpcJohanTown && option.Option == "Introduction")
        {
            await G.SetQuestFlags(player, [QfMetJohan, QfJohanIntroTownSeen]);
            await G.SetLeagueQuestFlags(player, [LqfJohanTownIntro, LqfKingsmarchUnlocked, LqfTalkInvest]);
            var state = VillageTownService.GetState(player);
            lock (state.Gate)
            {
                state.TutorialFlags |= VillageTutorialFlags.JohanIntroDone;
                VillageTownService.SaveLocked(state);
            }
            return false; // Let NpcDialogueModule play the audio/text!
        }

        if (npc.Npc.Id is NpcFaustusTown or NpcFaustusKingsmarch && option.Option == "Introduction")
        {
            await G.SetQuestFlags(player, [QfMetFaustusVillage]);
            await G.SetLeagueQuestFlags(player, [LqfFaustusMetInTown, LqfFaustusMet]);
            return false;
        }

        // Whenever a Village* management screen option is chosen, refresh village state first and let NpcScripts open it!
        if (option.Category is "VillageManageTown" or "VillageRecruitment" or "VillageShipping" or "VillageDisenchanting")
        {
            await VillageTownService.TickPlayerAsync(player);
            await Operations.OperationsSubsystem.TickOperationsAsync(player, 0.0);
            await VillageTownService.SyncStateAsync(player);
            if (option.Row is 3610 or 3611 && KingsmarchHubWorld.IsKingsmarch(player))
            {
                await KingsmarchHubWorld.SyncWorldVisualsAsync(player, VillageTownService.GetState(player));
                await KingsmarchHubWorld.SyncKingsmarchNpcsAsync(player);
            }
            return false; // Let NpcScripts.EndTalkScript send 0x007b for the exact screen!
        }

        // Kingsmarch DirtyStateMachine() NPCTalk rows (no FinishNPCChat/OpenScreen, so they run on option pick).
        if (option.Row is 3555 or 3564 or 3565 or 3592 or 3593 or 3601 or 3608
            && KingsmarchHubWorld.IsKingsmarch(player))
        {
            await KingsmarchHubWorld.SyncWorldVisualsAsync(player, VillageTownService.GetState(player));
            if (option.Row is 3555 or 3608)
                await KingsmarchHubWorld.SyncKingsmarchNpcsAsync(player);
        }

        return false;
    }

    /// <summary>Handles <see cref="GameEvents.NpcTalkScript"/> to record flags and transfer when <c>GoToKingsmarch()</c> runs.</summary>
    public static async Task<bool> OnNpcTalkScriptAsync(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk)
    {
        if (talk.GoToKingsmarch)
        {
            await G.SetQuestFlags(player, [QfMetJohan, QfJohanIntroTownSeen]);
            await G.SetLeagueQuestFlags(player, [LqfJohanTownIntro, LqfKingsmarchUnlocked, LqfTalkInvest]);
            var state = VillageTownService.GetState(player);
            lock (state.Gate)
            {
                state.TutorialFlags |= VillageTutorialFlags.JohanIntroDone;
                VillageTownService.SaveLocked(state);
            }
            if (AreaTransitionCatalog.HashOf(WaypointCatalog.Kingsmarch) is { } kingsmarch && player.Layout.Hash != kingsmarch)
                await G.ChangeArea(player, new PendingTransfer(kingsmarch, 0, false, AtSpawn: true)
                    { TransitionType = InstanceTransfer.TransitionWaypoint }, $"{npc.Npc.Name}: GoToKingsmarch");
            return true;
        }
        return false;
    }

    public static async Task VisitKingsmarchAsync(Player player, string why)
    {
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) return;
        if (!player.Character.LeagueQuestFlags.Contains(LqfKingsmarchUnlocked))
        {
            await PlayerOf(player).Tell("Talk to Johan in Karui Shores to unlock Kingsmarch.");
            return;
        }
        if (AreaTransitionCatalog.HashOf(WaypointCatalog.Kingsmarch) is { } kingsmarch && player.Layout.Hash != kingsmarch)
            await G.ChangeArea(player, new PendingTransfer(kingsmarch, 0, false, AtSpawn: true)
                { TransitionType = InstanceTransfer.TransitionWaypoint }, why);
    }

    public static Func<Player, double, Task>? TickFor(Player player)
    {
        if (!ShouldSyncVillage(player)) return null;
        return async (p, dt) =>
        {
            var acc = TickAccumulators.GetOrCreateValue(p);
            acc.Seconds += dt;
            if (acc.Seconds < 1.0) return;
            acc.Seconds = 0.0;
            acc.Elapsed += 1.0;
            await VillageTownService.TickPlayerAsync(p);
            await ReconcileProductionQuestProgressAsync(p);
            if (KingsmarchHubWorld.IsKingsmarch(p) && acc.Elapsed >= acc.NextHubCalloutAt)
                await TryTriggerHubNpcCalloutAsync(p, acc);
        };
    }

    static async Task TryTriggerHubNpcCalloutAsync(Player player, TickAccumulator acc)
    {
        var pos = player.Walk.Position(G.AreaTime(player));
        uint faustusId = 0, recruiterId = 0;
        lock (player.Npcs)
        {
            foreach (var (id, npc) in player.Npcs)
            {
                if (npc.Npc.Id == NpcFaustusKingsmarch)
                {
                    int dx = npc.X - pos.X, dy = npc.Y - pos.Y;
                    if (dx * dx + dy * dy <= 40 * 40) faustusId = id;
                }
                else if (npc.Npc.Id == NpcPrefix + "VillageRecruiter")
                {
                    int dx = npc.X - pos.X, dy = npc.Y - pos.Y;
                    if (dx * dx + dy * dy <= 40 * 40) recruiterId = id;
                }
            }
        }
        if (faustusId != 0)
        {
            string fn = acc.FaustusNearbyPlayed ? "PlayWildAudio" : "TriggerNearbyAudio";
            acc.FaustusNearbyPlayed = true;
            acc.NextHubCalloutAt = acc.Elapsed + 45.0;
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try { await G.SendWorldRecord(player, faustusId, InstanceEntities.CallFunction(faustusId, fn), $"0x0285 VillageFaustus {fn}"); }
            catch { }
            finally { Program.ViewOf.Value = previousView; }
        }
        else if (recruiterId != 0)
        {
            acc.NextHubCalloutAt = acc.Elapsed + 45.0;
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try { await G.SendWorldRecord(player, recruiterId, InstanceEntities.CallFunction(recruiterId, "PlayWildAudio"), "0x0285 VillageRecruiter PlayWildAudio"); }
            catch { }
            finally { Program.ViewOf.Value = previousView; }
        }
    }

    public static Task OnPlayerLeavingAsync(Player player, string why)
    {
        VillageTownService.UntrackPlayer(player);
        KingsmarchHubWorld.OnPlayerLeaving(player);
        if (ShouldSyncVillage(player))
        {
            var state = VillageTownService.GetState(player);
            lock (state.Gate)
            {
                if (VillageTownService.SimulateLocked(state, VillageTownService.ClockUtcSeconds()) || state.Dirty)
                    VillageTownService.SaveLocked(state);
            }
        }
        return Task.CompletedTask;
    }

    public static Task OnCharacterAtRestAsync(Player player)
    {
        VillageTownService.UntrackPlayer(player);
        if (!ShouldSyncVillage(player)) return Task.CompletedTask;
        var state = VillageTownService.GetState(player);
        lock (state.Gate)
        {
            if (VillageTownService.SimulateLocked(state, VillageTownService.ClockUtcSeconds()) || state.Dirty)
                VillageTownService.SaveLocked(state);
        }
        return Task.CompletedTask;
    }

    // ---- Quest progression notifications from economy / map ores ----------------------------------------------------

    public static Task OnFirstRecruitHiredAsync(Player player) =>
        SetMissingLeagueFlagsAsync(player, [LqfRecruitHired]);

    public static Task OnFirstGoldDepositedAsync(Player player) =>
        SetMissingLeagueFlagsAsync(player, [LqfGoldDeposited, LqfTutorialComplete]);

    public static Task OnFirstWorkerAssignedAsync(Player player, byte jobRow)
    {
        if (jobRow is >= VillageData.JobMiningFirst and <= VillageData.JobMiningLast)
            return SetMissingLeagueFlagsAsync(player, [LqfAssignedMiner, LqfMiningQuestComplete]);
        return Task.CompletedTask;
    }

    /// <summary>Called when a player discovers/clears a Strange Ore encounter in maps (Quest 197 <c>settlers_mining</c>).</summary>
    public static Task OnStrangeOreDiscoveredAsync(Player player, bool cleared) =>
        SetMissingLeagueFlagsAsync(player, cleared ? [LqfDiscoverStrangeOres, LqfClearedStrangeOre] : [LqfDiscoverStrangeOres]);

    // ---- Side-quest activity milestones (Quest 198..202) -------------------------------------------

    public static Task OnShipmentDispatchedAsync(Player player) =>
        SetMissingLeagueFlagsAsync(player, [LqfShipmentDispatched]);

    public static Task OnShippingRewardsClaimedAsync(Player player) =>
        SetMissingLeagueFlagsAsync(player, [LqfShippingRewardsClaimed]);

    public static Task OnFarmCropsAssignedAsync(Player player) =>
        SetMissingLeagueFlagsAsync(player, [LqfFarmCropsAssigned]);

    public static Task OnItemDisenchantedAsync(Player player) =>
        SetMissingLeagueFlagsAsync(player, [LqfItemDisenchanted]);

    public static Task OnRunnerMapCompletedAsync(Player player) =>
        SetMissingLeagueFlagsAsync(player, [LqfRunnerMapCompleted]);

    /// <summary>Catches up the two side-quest milestones whose completed state is still in the village snapshot:
    /// a planted crop and any refined-bar stock. Called after simulated production and on area entry.</summary>
    static async Task ReconcileProductionQuestProgressAsync(Player player)
    {
        var state = VillageTownService.GetState(player);
        bool cropsPlanted = false, barSmelted;
        lock (state.Gate)
        {
            foreach (byte crop in state.FarmPlotCropResource)
                if (crop is >= VillageData.ResWheat and <= VillageData.ResOrbisfera) { cropsPlanted = true; break; }
            // Once a bar exists the milestone is earned even if a shipment spends it before this tick. The latch is
            // part of the village save, and stock remains a catch-up source for saves from before the latch existed.
            barSmelted = state.TutorialFlags.HasFlag(VillageTutorialFlags.FirstBarSmelted);
            if (!barSmelted)
                for (int resource = VillageData.ResRefinedIron; resource <= VillageData.ResRefinedVerisium; resource++)
                    if (state.Resources[resource] != 0) { barSmelted = true; break; }
        }
        var milestones = new List<int>(2);
        if (cropsPlanted) milestones.Add(LqfFarmCropsAssigned);
        if (barSmelted) milestones.Add(LqfBarSmelted);
        if (milestones.Count > 0) await SetMissingLeagueFlagsAsync(player, milestones);
    }

    static async Task EnsureKingsmarchUnlockedFlagsAsync(Player player)
    {
        var desired = new List<int>(KingsmarchCoreLeagueFlags);
        var state = VillageTownService.GetState(player);
        lock (state.Gate)
        {
            if (state.TutorialFlags.HasFlag(VillageTutorialFlags.FirstGoldDeposited))
            {
                desired.Add(LqfGoldDeposited);
                desired.Add(LqfTutorialComplete);
            }
            if (state.TutorialFlags.HasFlag(VillageTutorialFlags.FirstWorkerAssigned))
            {
                desired.Add(LqfAssignedMiner);
                desired.Add(LqfMiningQuestComplete);
            }
        }
        await SetMissingLeagueFlagsAsync(player, desired);
        if (!G.ClientHasQuestFlag(player, QfMetJohan))
            await G.SetQuestFlags(player, [QfMetJohan, QfJohanIntroTownSeen]);
    }

    static async Task EnsureBaselineAccessFlagsAsync(Player player)
    {
        await SetMissingLeagueFlagsAsync(player, [LqfKingsmarchUnlocked, LqfTalkInvest]);
    }

    static async Task SetMissingLeagueFlagsAsync(Player player, IEnumerable<int> desired)
    {
        var missing = desired.Where(f => !player.Character.LeagueQuestFlags.Contains(f)).Distinct().ToArray();
        if (missing.Length > 0)
            await G.SetLeagueQuestFlags(player, missing);
    }
}

/// <summary>
/// Single registration entry point for the Kingsmarch Hub World, Karui Shores Intro, and Core Idle Town Engine.
/// Wired from <c>SettlersModule</c> with a 2-line call (<see cref="LoadGameData"/> + <see cref="Register"/>).
/// </summary>
public static class TownSubsystem
{
    public static void LoadGameData()
    {
        VillageData.LoadGameData();
        KingsmarchHubWorld.LoadGameData();
    }

    public static void Register(IModuleContext context)
    {
        string id = context.Manifest.Id;
        context.Lifetime.Own(new Cleanup());

        VillageTownService.OnStateSynced += KingsmarchHubWorld.SyncWorldVisualsAsync;

        // VillageRules (row 155, 0x9b) rides the 0x1d area header globally across all zones
        // (verified in retail captures across towns, hideouts, maps, Delve, Menagerie, and Monastery)
        // so live Kingsmarch town state and shipment/mapper toasts work everywhere.
        GameEvents.AreaRuleset.Add(id, player =>
        {
            if (!KaruiShoresIntro.NeedsVillageRuleset(player)) return null;
            return (InstanceVillage.RulesetRow, null);
        });
        GameEvents.AreaQuestFlags.Add(id, KaruiShoresIntro.AreaQuestFlags);
        GameEvents.NpcUsesLeagueFlags.Add(id, KaruiShoresIntro.UsesNpcLeagueFlags);
        GameEvents.AreaGenerated.Add(id, KingsmarchHubWorld.OnAreaGeneratedAsync);
        GameEvents.PlayerEntered.Add(id, KaruiShoresIntro.OnPlayerEnteredAsync);
        GameEvents.ObjectUse.Add(id, KingsmarchHubWorld.OnObjectUseAsync);
        GameEvents.NpcOption.Add(id, KaruiShoresIntro.OnNpcOptionAsync);
        GameEvents.NpcTalkScript.Add(id, KaruiShoresIntro.OnNpcTalkScriptAsync);
        GameEvents.AreaTick.Add(id, KaruiShoresIntro.TickFor);
        GameEvents.PlayerLeaving.Add(id, KaruiShoresIntro.OnPlayerLeavingAsync);
        GameEvents.CharacterAtRest.Add(id, KaruiShoresIntro.OnCharacterAtRestAsync);
        GameEvents.RulesetAction(InstanceVillage.RulesetRow).Add(id, VillageWorkersAndEconomy.HandleCommandAsync);
        GameEvents.Packet(InstanceWaypoints.VisitKingsmarchId).Add(id, async (player, _) =>
        {
            await KaruiShoresIntro.VisitKingsmarchAsync(player, "World panel Kingsmarch pin");
            return true;
        });
        GameEvents.Packet(InstanceItems.CommandId).Add(id, async (player, bytes) =>
        {
            if (InstanceItems.ReadCommand(bytes).Id != InstanceItems.WarpToKingsmarchCommand) return false;
            await KaruiShoresIntro.VisitKingsmarchAsync(player, "/kingsmarch");
            return true;
        });
    }

    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            KaruiShoresIntro.ResetCaches();
            VillageTownService.Reset();
        }
    }
}
