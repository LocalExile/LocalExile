using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Mercenary;

/// <summary>
/// Complete retail 3.29 Mercenaries of Trarthus system:
/// <list type="bullet">
/// <item>Encounter spawning (maps, campaign Act 3+, Warrants, plus <see cref="GameEvents.EncounterSpawn"/> hook for mods)</item>
/// <item>Full <c>MercenaryEncounterRules</c> (<c>0xa1</c>) flow: visuals, full record + manager-1 gear &amp; rucksack inventories,
/// opt-in, wager cost, Take Item, Rematch (Warrant), Hire (Join/Reserve), and Should Recruit temporary allies</item>
/// <item>Full <c>MercenaryAreaRules</c> (<c>0xa2</c>) permanent (keys 0..2) &amp; temporary (key 3) roster with atomic persistence,
/// Town/Hideout reserved NPCs, Loadout UI (<c>0x7b 0x60</c>), equipment validation (<c>CanMercenaryEquipItem</c>), and <c>C→S 0x010c</c> quick-move</item>
/// <item>Live Companion AI, combat skills &amp; supports, non-curse aura sharing (<c>Bestowed Knighthood</c>), taunt, damage/recoup/death, and Link integration</item>
/// </list>
/// </summary>
public sealed partial class MercenaryModule : IModule
{
    const string StateKey = "Mercenary.Encounter";
    const string RosterSaveKey = "mercenary.roster";
    const string PendingGrantsKey = "mercenary.pendingGrants";

    /// <summary>The draws of the encounter, apart from the packs' (the same instance gets the same mercenary).</summary>
    const int RollTag = 0x4d657263, PlanTag = 0x4d657232;

    /// <summary>Where the encounter is, in this instance: kept in <c>Instance.ContentState</c> too, so a module reload does not lose it.</summary>
    public enum Stage { None, Met, Talk, Countdown, Duel, Hired, Failed }

    /// <summary>The duel outcome chosen in the encounter window before the countdown starts.</summary>
    public enum DuelOfferKind { None, TakeGearItem, TakeRucksack, Rematch, Hire, Custom }

    /// <summary>One durable victory grant, paid into the recipient's state at most once before any presentation send.</summary>
    public sealed class DuelPayout
    {
        /// <summary>Stable id of this grant; enqueueing and settling are idempotent by this id.</summary>
        public string Id { get; set; } = "";
        public string Recipient { get; set; } = "";
        public bool IsGold { get; set; }
        public uint Gold { get; set; }
        public Item? Item { get; set; }
        public string Log { get; set; } = "";
        /// <summary>Retained for old instance-ledger saves; the persistent mailbox removes a grant once delivered.</summary>
        public bool Settled { get; set; }
        public int RewardX { get; set; }
        public int RewardY { get; set; }
        public int RewardOrdinal { get; set; }
        public int RewardSeed { get; set; }
        public byte RewardLevel { get; set; }
        public string? RewardAreaId { get; set; }
        public ulong RewardInstanceNumber { get; set; }
        /// <summary>Consecutive failed delivery attempts; used only for bounded, exponentially spaced retries.</summary>
        public int Attempts { get; set; }
        public long NextAttemptUtcTicks { get; set; }
    }

    /// <summary>A character's durable inbox. It is independent of the encounter's map instance and survives its expiry.</summary>
    public sealed class PendingGrants
    {
        public List<DuelPayout> Grants { get; set; } = [];
    }

    public sealed class Run
    {
        public bool Rolled { get; set; }
        public Stage Stage { get; set; }
        public int Class { get; set; } = -1;
        public int Build { get; set; } = -1;
        public int X { get; set; }
        public int Y { get; set; }
        public byte Level { get; set; }
        public int Seed { get; set; }
        /// <summary>The mercenary's body now (the met one, then the duel opponent) and, at the end, the hired one.</summary>
        public uint Body { get; set; }
        public uint Hired { get; set; }
        public double Clock { get; set; }
        public int Steps { get; set; }

        // Wire identity (verified HASH16/HASH32)
        public uint FirstNameHash32 { get; set; }
        public uint SecondNameHash32 { get; set; }
        public ushort FlavourHash16 { get; set; }
        public List<MercenaryTables.RolledSkill> Skills { get; set; } = [];

        // Encounter offer & ownership
        public string? OwnerName { get; set; }
        public uint WagerCost { get; set; }
        public bool IsWarrantCall { get; set; }
        /// <summary>A campaign zone's guaranteed encounter (100% chance): no level gate and an empty Rucksack.</summary>
        public bool Guaranteed { get; set; }
        public DuelOfferKind ChosenOffer { get; set; }
        public string? CustomOfferId { get; set; }
        public string? CustomWinVoiceEvent { get; set; }
        public uint ChosenItemId { get; set; }
        public bool ShouldRecruit { get; set; }
        public bool HireJoinImmediately { get; set; }
        public string? DuelInitiator { get; set; }
        public uint WagerPaidByInitiator { get; set; }
        public List<string> OptedInPlayers { get; set; } = [];
        /// <summary>Victory grants snapshotted at settlement, before any awaits. Settled entries are never paid again.</summary>
        public bool DuelPayoutsPrepared { get; set; }
        public bool DuelPayoutsCommitted { get; set; }
        /// <summary>Stable identity for this encounter's refund and reward grants.</summary>
        public string PayoutLedgerId { get; set; } = Guid.NewGuid().ToString("N");
        public int DuelRewardX { get; set; }
        public int DuelRewardY { get; set; }
        public List<DuelPayout> DuelPayouts { get; set; } = [];
        public bool HireCommitted { get; set; }
        public int HiredKey { get; set; } = -1;
        [System.Text.Json.Serialization.JsonIgnore] public PermanentHireCommit? PendingHirePresentation;

        // Encounter gear (placed in manager-1 inventory 0x640) and optional rucksack (0x641)
        public List<MercenaryEquipment.Worn> Equipment { get; set; } = [];
        public List<InventoryItem> GearItems { get; set; } = [];
        public List<InventoryItem> RucksackItems { get; set; } = [];

        public List<Wild> Wilds { get; set; } = [];
        public bool WildsPlanned { get; set; }
        /// <summary>Whether the Mercenary said its first-approach line, and its line for a player walking off after talking.</summary>
        public bool Approached { get; set; }
        public bool RetreatSpoken { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] public bool Busy;
        [System.Text.Json.Serialization.JsonIgnore] public bool OutcomeDispatched;
        /// <summary>The duel opponent's last swing a combat line was considered for, and when one was last called.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public int VoiceSwing;
        [System.Text.Json.Serialization.JsonIgnore] public double LastCombatVoice = double.NegativeInfinity;
    }

    sealed record PlayerMercenarySnapshot(bool CanHaveFollower, bool AllowAllUniqueSlots, LuminaryBonuses Bonuses);
    sealed record EntitySyncSnapshot(IReadOnlyList<VisibleItem> Looks, IReadOnlyList<(uint Key, int Value)> ClientStats, uint Life);

    readonly ConditionalWeakTable<InstanceState, Run> runs = new();
    readonly ConditionalWeakTable<Player, object> toldEncounter = new();
    readonly ConditionalWeakTable<Player, object> sentEncounterData = new();
    readonly ConditionalWeakTable<Player, object> sentEncounterDetails = new();
    readonly ConditionalWeakTable<Player, object> toldAreaRules = new();
    readonly ConditionalWeakTable<Player, CompanionRuntime> companions = new();
    readonly ConditionalWeakTable<Player, ConcurrentDictionary<byte, int>> withdrawnMercenaries = new();
    readonly ConditionalWeakTable<Player, PlayerAllyBuffHolder> playerAllyBuffs = new();
    readonly ConditionalWeakTable<Player, Dictionary<uint, byte>> loadoutNpcs = new();
    readonly ConditionalWeakTable<Player, PlayerMercenarySnapshot> lastPlayerSnapshot = new();
    readonly ConditionalWeakTable<Player, Dictionary<uint, EntitySyncSnapshot>> lastEntitySync = new();
    readonly ConditionalWeakTable<Player, object> refreshingPlayer = new();
    readonly ConditionalWeakTable<Player, SemaphoreSlim> pendingGrantGates = new();
    IModuleContext context = null!;

    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    /// <summary>This module's game data, built when it loads (before the Gateway listens); a test that uses the module calls it once.</summary>
    public static void LoadData() => MercenaryTables.LoadGameData();

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        context = module;
        string id = module.Manifest.Id;
        module.Lifetime.Own(new Cleanup(() =>
        {
            foreach (var (p, comp) in companions)
            {
                void Clear(GameArea area)
                {
                    if (!ReferenceEquals(p.Area, area)) return;
                    HashSet<Player>? allyRefresh = null;
                    using (ProjectileMutation(p, advance: false))
                    {
                        // The body remains in the area. The next module binds its own callbacks to that same
                        // body, without spawning a second one or counting this as another area for a recruit.
                        // An owner can leave before the next module binds, or the module may stay disabled.
                        RetirePlacedObjects(p, area, CollectAndClearCompanionObjects(p, comp));
                        bool bodyRemains = false;
                        if (!comp.Closed && !p.Closed && !p.LeavingArea && !comp.Monster.Dead
                            && p.Companion?.EntityId == comp.EntityId && p.Instance is { } instance)
                        {
                            var kept = new KeptCompanion(comp.EntityId, comp.Mercenary.Key, comp.Mercenary.Seed,
                                comp.ShieldPool.Capture(AreaTime(p)), comp.Cooldowns, comp.LastUsedAt,
                                [],
                                double.IsFinite(comp.LastCombatVoice) ? comp.LastCombatVoice : null);
                            instance.ContentState[CompanionKey(p)] = JsonSerializer.Serialize(kept);
                            bodyRemains = true;
                        }
                        comp.Closed = true;
                        ClearCompanionSelfBuffs(p, comp, bodyRemains);
                        ClearCompanionSharedAuras(p, comp.EntityId);
                        ClearCompanionBlasphemyAurasLocked(p, comp, p.Closed ? p.Area.Time : AreaTime(p));
                        ClearCompanionTauntsLocked(p, comp.EntityId);
                        ClearCompanionAllyBuffsLocked(p, comp, ref allyRefresh);
                        bool hadAllyAura = HasCompanionAllyAura(p.Companion, comp.EntityId, out bool hadKingmaker);
                        if (p.Companion is { } activeComp && activeComp.EntityId == comp.EntityId)
                        {
                            ClearCompanionBootEffectsLocked(activeComp);
                            p.Companion = null;
                        }
                        if (hadAllyAura) NotifyCompanionAllyAurasChanged(p, hadKingmaker);
                    }
                    RefreshAllyBuffRecipientsOutsideLock(allyRefresh);
                }
                if (p.Area.Driven && !p.Area.Owned) p.Area.Defer(Clear);
                else Clear(p.Area);
            }
            foreach (var (p, holder) in playerAllyBuffs)
            {
                void Clear(GameArea area)
                {
                    if (!ReferenceEquals(p.Area, area)) return;
                    HashSet<Player>? allyRefresh = null;
                    using (ProjectileMutation(p, advance: false))
                    {
                        var cleared = holder.ClearAll();
                        if (cleared.Length > 0)
                        {
                            foreach (var g in cleared)
                                if (g.Area == p.Area)
                                    p.Area.Buffs.Clear(p.Id, g.BuffRow, g.SourceEntityId, tag: g.Tag);
                            InvalidatePlayerStatSources(p);
                            (allyRefresh ??= []).Add(p);
                        }
                    }
                    RefreshAllyBuffRecipientsOutsideLock(allyRefresh);
                }
                if (p.Area.Driven && !p.Area.Owned) p.Area.Defer(Clear);
                else Clear(p.Area);
            }
            Plans.Clear();
            runs.Clear();
            toldEncounter.Clear();
            sentEncounterData.Clear();
            sentEncounterDetails.Clear();
            toldAreaRules.Clear();
            companions.Clear();
            withdrawnMercenaries.Clear();
            playerAllyBuffs.Clear();
            loadoutNpcs.Clear();
            hideoutBanners.Clear();
            lastPlayerSnapshot.Clear();
            lastEntitySync.Clear();
            refreshingPlayer.Clear();
        }));
        GameEvents.AreaRuleset.Add(id, player =>
        {
            if (MercenaryTables.AreaRulesRow is not { } row) return null;
            lock (toldAreaRules) toldAreaRules.AddOrUpdate(player, new object());
            return (row, null);
        });
        GameEvents.AreaRuleset.Add(id, player =>
        {
            if (IsTownOrHideout(player) || MercenaryTables.EncounterRulesRow is not { } row) return null;
            lock (toldEncounter) toldEncounter.AddOrUpdate(player, new object());
            return (row, null);
        });
        // The roll, once per instance and before its seed: the camp room is a generation input of both sides.
        InstanceEvents.TerrainPluginStates.Add(id, PlanTerrain);
        GameEvents.AreaPopulated.Add(id, Place);
        GameEvents.PlayerEntered.Add(id, Enter);
        GameEvents.ShrineBuffGranted.Add(id, ShareShrineBuff);
        GameEvents.HideoutObjectMoved.Add(id, BannerMoved);
        GameEvents.AreaTick.Add(id, BindAreaTick);
        GameEvents.CompanionTick.Add(id, TickCompanion);
        GameEvents.AreaQuestFlags.Add(id, EncounterQuestFlags);
        GameEvents.NpcTalk.Add(id, Talk);
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, HandleRulesetAction);
        GameEvents.Packet(InstanceItems.MercenaryQuickMoveId).Add(id, HandleQuickMove);
        GameEvents.InventoryPlacementRefusal.Add(id, ValidateMercenaryPlacement);
        GameEvents.InventoryItemAction.Add(id, HandleMercenaryItemAction);
        GameEvents.InventoryChanged.Add(id, OnInventoryChanged);
        GameEvents.PlayerStatsChanged.Add(id, OnPlayerStatsChanged);
        GameEvents.PlayerStatSources.Add(id, WithCompanionAllyBuffStats);
        GameEvents.PlayerLeaving.Add(id, OnPlayerLeaving);
        GameEvents.TransientClosing.Add(id, CloseCompanionTransient);
        GameEvents.PlayerDied.Add(id, OnPlayerDied);
        GameEvents.Resurrected.Add(id, OnPlayerResurrected);
        GameEvents.Kill.Add(id, OnKill);
        GameEvents.Kill.Add(id, OnCompanionDominatedKill);
        GameEvents.Kill.Add(id, OnCompanionGravebindKill);
        GameEvents.Kill.Add(id, WildKilled);
        GameEvents.Kill.Add(id, KillUniqueVoice);
        GameEvents.MapOpening.Add(id, Opening);
        GameEvents.MapDeviceAcceptsItem.Add(id, AcceptsMapDeviceItem);
        GameEvents.MercenaryEncounterInspect.Add(id, InspectEncounter);
        GameEvents.MercenaryEncounterAction.Add(id, HandleEncounterActionRequest);
        GameEvents.MercenaryExiledAttributesRead.Add(id, ReadExiledAttributes);
        GameEvents.MercenaryExiledAttributesWrite.Add(id, WriteExiledAttributes);
    }

    sealed record KeptCompanion(uint Id, byte Key, int Seed, EnergyShield.Snapshot Shield,
        Dictionary<int, double> Cooldowns, Dictionary<int, double> LastUsedAt, List<uint> Removals, double? LastCombatVoice);

    static string CompanionKey(Player player) => $"Mercenary.Follower.{player.Id}";

    Func<Player, double, Task> BindAreaTick(Player start)
    {
        // AreaTick binds once per subscription and player. A previous module's cleanup can still be
        // queued for the next frame when this subscription binds.
        if (companions.TryGetValue(start, out _) ||
            (start.Companion is null && start.Instance?.ContentState.ContainsKey(CompanionKey(start)) != true)) return Tick;
        bool resume = true;
        return async (player, seconds) =>
        {
            if (resume && player.Companion is null)
            {
                resume = false;
                if (player.Instance.ContentState.TryRemove(CompanionKey(player), out var json)
                    && JsonSerializer.Deserialize<KeptCompanion>(json) is { } kept && !player.Closed && !player.LeavingArea)
                {
                    // An older module may still have handed off pending removals.
                    foreach (uint obj in kept.Removals)
                        await SendWorldRemoval(player, obj, $"0x02bd remove mercenary object 0x{obj:x} on reload");
                    if (Alive(player) && player.Companion is null)
                        await SpawnActiveCompanionIfEligible(player, LoadRoster(player), resume: kept);
                }
            }
            await Tick(player, seconds);
        };
    }

    static byte AreaLevelOf(Player player) =>
        (byte)Math.Clamp(player.Instance.Map?.Area.Level
            ?? MercenaryTables.AreaOf(player.Layout.Id)?.AreaLevel
            ?? player.Pools.Level, 1, 100);

    Run? Peek(Player player)
    {
        if (runs.TryGetValue(player.Instance, out var run)) return run;
        if (!player.Instance.ContentState.TryGetValue(StateKey, out var text)) return null;
        return runs.GetValue(player.Instance, _ => JsonSerializer.Deserialize<Run>(text) ?? new());
    }

    Run State(Player player) => Peek(player) ?? runs.GetValue(player.Instance, _ => new());

    void Save(Player player, Run run)
    {
        string json;
        lock (run) json = JsonSerializer.Serialize(run);
        player.Instance.ContentState[StateKey] = json;
    }

    static bool CanHavePermanentFollower(Player player)
    {
        bool native = PlayerStatValues(player).GetValueOrDefault(Stat.CanHaveActiveMercenaryFollower) > 0;
        return GameEvents.ResolveCompanionRules(player, native).CanHavePermanentFollower;
    }

    static bool IsTownOrHideout(Player player) => IsNonCombatHub(player) || MercenaryTables.IsTownOrHideout(player.Layout.Id);
}
