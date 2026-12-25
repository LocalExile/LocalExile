using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The Allflame league (the client's "Deepwater"): its league category, the league's area stat, the ways to The Sovereign
/// (the World panel pin, /boat, the rowboat on The Coast), the hub's ruleset and its quest table (DeepwaterQuests), and the
/// encounter areas' grid (DeepwaterGrid), ruleset and run (DeepwaterRun: the lanterns and their light, the monsters, the
/// Sulphur nodes, chests and interactables of DeepwaterLoot, the collapse, and the capsules and Bathysphere of
/// DeepwaterExtraction), charts as items (DeepwaterCharts), The Sovereign's deck (DeepwaterHub: the Chart Locker, the chart
/// device and the Voyage planner) where a chart or a board starts a run (DeepwaterStart), Vesper's Allflame crafting and
/// Ducats (DeepwaterCrafting, DeepwaterDucats), Cursed Ducats (DeepwaterCursedDucats), and Messages in a Bottle
/// (DeepwaterBottles).</summary>
public sealed partial class DeepwaterModule : IModule
{
    /// <summary>The Sovereign (<c>WorldAreas</c> DeepwaterHub, area type 53).</summary>
    public const string HubId = "DeepwaterHub";
    /// <summary>The Coast's rowboat to The Sovereign, which only the Deepwater variant of The Coast places (toisland.arm). The
    /// client makes it targetable once the character has <see cref="IntroductionSeen"/>.</summary>
    public const string Rowboat = "Metadata/Terrain/Leagues/Deepwater/Act1_Coast/DeepwaterTutorialBoat";
    internal const string Coast = "1_1_2";
    /// <summary>QuestFlags 3552, set by Valerie's "Ready for Adventure?" (NPCTalk 3932).</summary>
    internal const string IntroductionSeen = "DeepwaterNPCIntroductionSeen";
    /// <summary>QuestFlags 3556, set on the first arrival on The Sovereign (DeepwaterQuests).</summary>
    internal const string HubVisited = "DeepwaterHubVisited";
    // LeagueNames' Id of the Allflame league.
    const string LeagueName = "Deepwater";

    /// <summary>The league category of the Allflame leagues: LeagueCategoryToDisplayName's Id for LeagueNames "Deepwater"
    /// (59). The client picks The Coast's and The Ship Graveyard's Deepwater topologies by it and enables the World panel's
    /// Deepwater pin (SpecialMapPins <c>__col5</c>) only when it is sent.</summary>
    static int? Category;

    static void LoadModuleData()
    {
        int? name = ClientTables.TableOrEmpty("LeagueNames").FirstOrDefault(r => r.Text("Id") == LeagueName) is { Table: not null } row ? row.Index : null;
        if (name is null) { Category = null; return; }
        foreach (var r in ClientTables.TableOrEmpty("LeagueCategoryToDisplayName"))
            if (r.LongOrNull("LeagueName") == name) { Category = r.IntOrNull("Id"); return; }
        Category = null;
    }

    /// <summary>Builds all Deepwater game data eagerly at startup (before the Gateway listens) and on module load.</summary>
    public static void LoadData()
    {
        LoadModuleData();
        DeepwaterConstants.LoadGameData();
        DeepwaterBoard.LoadGameData();
        DeepwaterBoardRules.LoadGameData();
        DeepwaterGrid.LoadGameData();
        DeepwaterHubRuleset.LoadGameData();
        DeepwaterRuleset.LoadGameData();
        DeepwaterCharts.LoadGameData();
        DeepwaterChartStats.LoadGameData();
        DeepwaterBottles.LoadGameData();
        DeepwaterLanterns.LoadGameData();
        DeepwaterLocker.LoadGameData();
        DeepwaterMonsters.LoadGameData();
        DeepwaterAltars.LoadGameData();
        DeepwaterLoot.LoadGameData();
        DeepwaterEncounters.LoadGameData();
        DeepwaterExtraction.LoadGameData();
        DeepwaterCrafting.LoadGameData();
        DeepwaterCursedDucats.LoadGameData();
        DeepwaterProgression.LoadGameData();
        DeepwaterSpeech.LoadGameData();
        DeepwaterUpgrades.LoadGameData();
        DeepwaterVelka.LoadGameData();
        DeepwaterClientCalls.LoadGameData();
    }

    /// <summary>True for The Sovereign hub and the encounter areas that embed The Sovereign as record 1.</summary>
    internal static bool IsDeckArea(string areaId) =>
        areaId == HubId || DeepwaterGrid.IsEncounter(areaId);

    /// <summary>True when <paramref name="player"/> is on The Sovereign hub or on the encounter's PseudoHub deck
    /// (<c>QF 3625 InMyDeepwaterPseudoHub</c>).</summary>
    internal static bool IsOnDeck(Player player)
    {
        string area = PlayerOf(player).AreaId;
        return area == HubId || (DeepwaterGrid.IsEncounter(area) && ClientHasQuestFlag(player, DeepwaterConstants.InPseudoHub));
    }

    // Rulesets row (S→C 0x1f) DeepwaterHubRules (ClientDeepwaterHub; the hub's windows look it up by row and use it without
    // a null check): DeepwaterHubRuleset.
    // DeepwaterRules (ClientDeepwater, DeepwaterRuleset.Row): its per-frame update (0x1416851b0) looks the DeepwaterPlugin
    // terrain plugin up (0x141685030) without a null check, so it goes only to the areas whose WorldAreas TerrainPlugin is
    // that plugin: the client creates it there at every generation (0x141eca930). On The Sovereign and The Twilight Strand
    // it closed the client (Agents/docs/protocol/03 §8).

    /// <summary>The pin and /boat reach The Sovereign once Valerie's Coast introduction sets <c>LQF 1834</c>
    /// (<c>DeepwaterBoatUnlocked</c>), or for legacy saves that already visited (<see cref="HubVisited"/>).</summary>
    static bool Unlocked(Player player) => DeepwaterProgression.BoatUnlocked(player);

    sealed class State
    {
        public long NextLanternHint;
        public uint Boat;
        public (int X, int Y) BoatAt;
        public int BoatReach;
        public uint CoastValerie;
        public bool CoastIntroPlayed;
        /// <summary>Area time until which the Coast's Valerie is looked for again: the quest engine (QuestObjects, whose
        /// PlayerEntered runs after this module's) creates her after this module's entry handler has run.</summary>
        public double CoastLookupUntil;
        // The deck's Chart Locker and Bathysphere (DeepwaterHub / PseudoHub).
        public uint Locker, Portal;
        /// <summary>The Bathysphere's minimap locator (ChartPortalLocator), mirroring the portal's <c>ready</c>.</summary>
        public uint Locator;
        /// <summary>The standalone Sovereign's CollectionChest (the run's deck has its own, DeepwaterExtraction).</summary>
        public uint Chest;
        public (int X, int Y) ChestAt;
        public int ChestReach;
        public (int X, int Y) LockerAt, PortalAt;
        public int LockerReach, PortalReach;
        public bool LockerOpen, LockerLidOpen, DeckSpawned;
        public NpcDialogue? LockerReopen;
        // Valerie's "Take Chart": the chart device opens with its reward window, and again once the reward is taken.
        public NpcDialogue? DeviceAfterReward;
        public bool DeviceWithReward;
        // A started Chart or Voyage waiting at the deck's Bathysphere (DeepwaterStart), when its opening ends (instance
        // seconds, 0 once open), and a start waiting for the collection's confirmation (op 8).
        public MapDevice.Run? Armed;
        public DeepwaterPlan? ArmedPlan;
        public double PortalOpenAt;
        /// <summary>When the deck next checks whether this player became its map owner (DeepwaterHub.TickDeck).</summary>
        public double NextOwnerCheck;
        public Func<Task>? Confirm;
        /// <summary>True while this connection is reloading the same encounter instance in place (e.g., choosing a Bloodline).</summary>
        public bool SameInstanceReload;
    }

    readonly ConditionalWeakTable<IPlayer, State> _states = new();
    // One run per encounter instance (a party and a re-entry see the same lanterns).
    readonly ConditionalWeakTable<InstanceState, DeepwaterRun> _runs = new();
    readonly DeepwaterLight _light = new();

    sealed class UnloadCleanup(Action onDispose) : IDisposable { public void Dispose() => onDispose(); }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        DeepwaterClientCalls.Log = module.Log;
        string id = module.Manifest.Id;
        GameEvents.ItemEnchantingQuery.Add(id, DeepwaterDucats.Enchantings);
        GameHooks.MonsterSpawned.Add(id, DeepwaterMonsters.ShieldPhantasm);
        module.Lifetime.Own(Quests.Register(id, [new DeepwaterQuests()]));
        // The league monsters' more life (DeepwaterLifeScalingPerLevel) and Cursed Ducat toughness more life, as Harvest's grove monsters.
        module.Lifetime.Own(MonsterModEffects.HandOverMore([DeepwaterMonsters.LevelMoreLife, DeepwaterCursedDucats.CursedMoreLife], []));
        // Velka's and Cressie's kit filter (staged sub-steps) and their combat barks (DeepwaterVelka.Speech.cs).
        module.Lifetime.Own(DeepwaterVelka.RegisterHooks());
        // Clear weak tables on hot-reload so live Gateway objects never pin this collectible ALC.
        module.Lifetime.Own(new UnloadCleanup(() =>
        {
            _states.Clear();
            foreach (var (instance, run) in _runs)
            {
                DeepwaterLanterns.UnloadTransfer(instance, run);
                DeepwaterExtraction.UnloadExtraction(instance, run);
            }
            _runs.Clear();
            _plans.Clear();
            _hubOwners.Clear();
            _light.Clear();
            DeepwaterBuffs.ClearCache();
            DeepwaterAltars.ClearCache(module);
            DeepwaterLanterns.ClearCache();
            DeepwaterClientCalls.Log = static _ => { };
        }));
        Func<Player, string, Task> failRun = (c, why) => RunFailed(module, c, why);
        LoadHub(module);
        // Right-clicking a Message in a Bottle (BaseItemTypes#5437) opens BottledItemRevealWindow (0x7b kind 0x6d).
        GameEvents.ItemUse.Add(id, (player, row, item, type) => DeepwaterBottles.Use(module, player, row, item, type));
        // Every area of the league is played in its category and carries map_deepwater_league (what the client's and the
        // server's extra terrain feature roll for Deepwater encounters read).
        InstanceEvents.LeagueCategory.Add(id, _ => Category);
        InstanceEvents.AreaStats.Add(id, _ => new Dictionary<uint, int> { [Stat.MapDeepwaterLeague] = 1 });
        // An encounter area's grid (0x1d extra data), chosen once per instance.
        // A run started from the deck gets its chart's or board's grid; any other (a /goto) a random one.
        InstanceEvents.TerrainPluginStates.Add(id, request => PlanOf(request.Map) is { } plan ? DeepwaterGrid.For(plan) : DeepwaterGrid.For(request.Area));
        // Row 172 DeepwaterHubRules on the hub and in the encounter areas, and row 171 DeepwaterRules in encounter areas,
        // before 0x21: the in-game UI looks both up once as it attaches to the area (0x140dba5d0 -> 0x1403fb7d0 /
        // 0x1404244b0). In encounter areas, also pre-populate IsDeepwaterLanternController (QF 3550, 0xc76229d8) and
        // IsMapOwner on player.Character before PlayerForCreation serializes 0x02bb, because 0x1403fb7d0 -> 0x1403fbb40
        // checks QF 3550 once on HUD attach to build the "Place Lantern (V)" prompt (ClientStrings 8425) and does not
        // re-run on later 0x02bc quest-flag updates.
        GameEvents.BeforeEnterMessages.Add(id, player =>
        {
            var modPlayer = PlayerOf(player);
            DeepwaterAltars.Arrive(player);
            string area = modPlayer.AreaId;
            bool isEncounter = DeepwaterGrid.IsEncounter(area);
            if (area != HubId && !isEncounter) return [];
            var result = new List<(string Log, byte[] Message)>(2);
            if (DeepwaterHubRuleset.Row is { } hub)
                result.Add(($"0x001f ruleset DeepwaterHubRules (row {hub})", InstanceProtocol.AddRuleset(hub)));
            if (isEncounter)
            {
                bool isController = false;
                bool isOwner = false;
                bool isEnded = false;
                if (player.Instance is { } instance)
                {
                    lock (_runs)
                    {
                        if (_runs.TryGetValue(instance, out var existing))
                        {
                            isEnded = existing.Phase == DeepwaterRun.RunPhase.Ended;
                            isController = !isEnded && existing.ControlsLanterns(modPlayer.Character);
                            isOwner = !isEnded && modPlayer.Character.Equals(existing.Owner, StringComparison.OrdinalIgnoreCase);
                        }
                        else
                        {
                            string expectedOwner = PlanOf(instance.Map)?.Owner ?? modPlayer.Character;
                            isController = isOwner = modPlayer.Character.Equals(expectedOwner, StringComparison.OrdinalIgnoreCase);
                        }
                    }
                }
                var removed = new List<string>(2);
                lock (player.Character.QuestFlagsLock)
                {
                    if (isController) player.Character.QuestFlags.Add(DeepwaterConstants.LanternController);
                    else if (player.Character.QuestFlags.Remove(DeepwaterConstants.LanternController)) removed.Add(DeepwaterConstants.LanternController);
                    if (isOwner) player.Character.QuestFlags.Add(DeepwaterConstants.MapOwner);
                    else if (!(isEnded && HubOwner(player)) && player.Character.QuestFlags.Remove(DeepwaterConstants.MapOwner))
                        removed.Add(DeepwaterConstants.MapOwner);
                }
                if (removed.Count > 0) CharacterSaves.ChangeQuestFlags(CharacterName(player), removed, on: false);
                player.RefreshBlockers();
                if (DeepwaterRuleset.Row is { } rules)
                    result.Add(($"0x001f ruleset DeepwaterRules (row {rules})", InstanceProtocol.AddRuleset(rules)));
            }
            return result;
        });
        // C→S 0x183: the World panel's Deepwater pin (enabled by the league category, disabled on The Sovereign itself).
        GameEvents.Packet(InstanceWaypoints.VisitDeepwaterHubId).Add(id, async (player, bytes) =>
        {
            uint from = bytes.Length >= 6 ? BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) : 0;
            byte flag = bytes.Length >= 7 ? bytes[6] : (byte)0;
            module.Log($"{PlayerOf(player).Character} <= 0x0183 World panel Deepwater pin (from object 0x{from:x}, u8 {flag})");
            // The u8 (1 with Ctrl held, which skips the client's "already there" test) is ignored, as for the other hub pins:
            // TravelTo opens no new instance, so on The Sovereign itself the click does nothing.
            if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
                || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded
                || !Unlocked(player) || PlayerOf(player).AreaId == HubId) return true;
            await TravelToHub(player, "World panel Deepwater pin");
            return true;
        });
        // /boat (Commands WarpToDeepwaterHub): every other command goes on to the Game module.
        GameEvents.Packet(InstanceItems.CommandId).Add(id, async (player, bytes) =>
        {
            if (InstanceItems.ReadCommand(bytes).Id != InstanceItems.WarpToDeepwaterHubCommand) return false;
            if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
                || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded
                || !Unlocked(player) || PlayerOf(player).AreaId == HubId) return true;
            await TravelToHub(player, "/boat");
            return true;
        });
        GameEvents.Command(id, "deepwater_voyage", "/deepwater_voyage (opens the active Deepwater Voyage panel)", async (player, _) =>
        {
            var area = PlayerOf(player).AreaId;
            if (area != HubId && !DeepwaterGrid.IsEncounter(area))
            {
                await PlayerOf(player).Tell("Current Voyage is only available on The Sovereign or inside an Allflame run.");
                return;
            }
            await OpenCurrentVoyage(player, "/deepwater_voyage");
        });
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                await DeepwaterAltars.Show(module, player);
                await SpawnRowboat(module, player);
                await SpawnCoastBathysphere(module, player);
                var modPlayer = PlayerOf(player);
                var enterState = _states.GetOrCreateValue(modPlayer);
                enterState.CoastValerie = await DeepwaterProgression.AnimateCoastValerie(player);
                enterState.CoastIntroPlayed = ClientHasQuestFlag(player, "DeepwaterNPCSeen");
                enterState.CoastLookupUntil = enterState.CoastValerie == 0 && modPlayer.AreaId == Coast ? AreaTime(player) + 10 : 0;
                await SpawnDeck(module, player);
                await StartRun(module, player);
                await DeepwaterFairgraves.Enter(module, player);
                // The Coral Nest, Cursed Treasure and Brinerot Plunder rooms of an ordinary area.
                string area = PlayerOf(player).AreaId;
                if (area != HubId && !DeepwaterGrid.IsEncounter(area)) await DeepwaterEncounters.Enter(module, player);
            }
            finally { Program.ViewOf.Value = previousView; }
        });
        // C→S 0x2ca: the encounter ruleset's actions (a lantern placed, a capsule's buttons) and the hub ruleset's (the
        // Loot window's Take All, the planner's ops: DeepwaterHub).
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, async (player, bytes) =>
        {
            return await HubAction(module, player, bytes) || await RulesetAction(module, player, bytes);
        });
        // C→S 0x0113: Ctrl + click an item out of the Loot window (inventory 114).
        GameEvents.Packet(InstanceItems.CollectionTakeId).Add(id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceItems.CollectionTakeLength) return false;
            await DeepwaterExtraction.TakeFromCollection(module, player, InstanceItems.ReadCollectionTake(bytes));
            return true;
        });
        // C→S 0x0114: Ctrl + click an item from the Loot window (inventory 114) directly into the open personal stash.
        GameEvents.Packet(InstanceStash.CollectionToStashId).Add(id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceStash.CollectionToStashLength) return false;
            await DeepwaterExtraction.MoveCollectionToStash(module, player, InstanceStash.ReadCollectionToStash(bytes));
            return true;
        });
        GameEvents.AreaTick.Add(id, GameEvents.Always(async (player, _) =>
        {
            DeepwaterAltars.State(player);
            await DeepwaterBuffs.Tick(module, player);
            await DeepwaterUpgrades.TickAdrenaline(module, player);
            await DeepwaterProgression.TickQuestPickups(player);
            await DeepwaterFairgraves.Tick(module, player);
            await DeepwaterEncounters.Tick(module, player);
            if (_states.TryGetValue(PlayerOf(player), out var coastState) && coastState.CoastLookupUntil > 0)
            {
                if (AreaTime(player) > coastState.CoastLookupUntil) coastState.CoastLookupUntil = 0;
                else if ((coastState.CoastValerie = await DeepwaterProgression.AnimateCoastValerie(player)) != 0) coastState.CoastLookupUntil = 0;
            }
            if (coastState is not null && coastState.CoastValerie != 0
                && !coastState.CoastIntroPlayed && ClientHasQuestFlag(player, "DeepwaterNPCSeen"))
            {
                coastState.CoastIntroPlayed = true;
                await DeepwaterSpeech.CoastIntro(player, coastState.CoastValerie);
            }
            await TickDeck(player);
            if (RunOf(player) is not { } run) return;
            await _light.Tick(module, player, run);
            await DeepwaterCollapse.Tick(module, player, run);
            await DeepwaterExtraction.Tick(module, player, run, failRun);
            await DeepwaterVelka.Tick(module, player, run);
            await DeepwaterSpawners.Tick(module, player, run);
            await DeepwaterTraps.Tick(module, player, run);
            await TickAutoLantern(module, player, run);
        }));
        // Flag loot before inventory insertion so it cannot merge into a secured stack.
        // Loot picked up after failure is removed at the next entry elsewhere (StartRun).
        GameEvents.GroundItemUse.Add(id, async (player, groundId, ground, use, requestedAt) =>
        {
            var catalog = ItemsFor(player);
            bool questPickup = DeepwaterVelka.IsQuestDrop(catalog, ground.Item)
                || DeepwaterUpgrades.IsUpgradePiece(ground.Item)
                || DeepwaterCursedDucats.IsCursedDucat(ground.Item)
                || ground.Item.TypeHash == DeepwaterFairgraves.AllflameItemHash;
            if (questPickup)
                DeepwaterProgression.NoteQuestPickup(player, groundId, ground.Item.TypeHash);
            else if (RunOf(player) is { } run && (run.Phase != DeepwaterRun.RunPhase.Ended || run.Failed)
                && !IsGold(ground))
            {
                await PickUpGroundItem(player, groundId, ground, use, requestedAt,
                    allowAutoEquip: false, pickupHeaderFlags: DeepwaterDredge.DredgeFlags);
                return true;
            }
            return false;
        });
        GameEvents.GroundItemPicked.Add(id, async (player, item, _) =>
        {
            if (!player.Character.HasQuestFlag(DeepwaterCharts.ChartFound) && DeepwaterCharts.IsChart(ItemsFor(player), item))
            {
                await SetQuestFlags(player, [DeepwaterCharts.ChartFound]);
                module.Log($"{PlayerOf(player).Character}: first Allflame chart picked up, {DeepwaterCharts.ChartFound} set");
            }
        });
        // Quest reward items: Valerie's tutorial chart component + Offers#131–138 tutorial rings & Sulphur stacks.
        GameEvents.RewardItem.Add(id, (player, offer, item, type) =>
            DeepwaterProgression.ResolveRewardItem(player, offer, DeepwaterCharts.RewardItem(player, offer, item, type), type));
        // The encounter areas are not maps, so "Resurrect at Checkpoint" revives in the instance: after a failed run the
        // player goes to The Sovereign instead (G).
        GameEvents.Resurrected.Add(id, async player =>
        {
            if (RunOf(player) is { Failed: true } && PlayerOf(player).AreaId != HubId)
                await TravelToHub(player, "resurrect after a failed Allflame run (G)");
        });
        GameEvents.PlayerLeaving.Add(id, async (player, reason) =>
        {
            _light.Forget(player);
            DeepwaterBuffs.Forget(player);
            DeepwaterUpgrades.ForgetAdrenaline(player);
            DeepwaterProgression.ForgetQuestPickups(player);
            DeepwaterLanterns.ForgetAuto(player);
            if (RunOf(player) is { } leavingRun) await DeepwaterLoot.RemovePointer(player, leavingRun);
            var state = _states.GetOrCreateValue(PlayerOf(player));
            // The owner left with a run armed: the others' Bathysphere closes (the chart comes back at the next entry).
            if (state.Armed is not null)
            {
                (state.Armed, state.ArmedPlan, state.PortalOpenAt) = (null, null, 0);
                await SetPortalReady(player, 0);
            }
            if (player.PendingTransfer is { } transfer)
                state.SameInstanceReload = !transfer.New
                    && transfer.Area == player.Layout.Hash
                    && (transfer.Instance == player.InstanceNumber || transfer.Instance == 0);
            // Same-instance reloads (e.g. choosing a Bloodline) keep their controller and pending lanterns.
            if (state.SameInstanceReload && player.LeavingArea) return;
            state.SameInstanceReload = false;
            if (RunOf(player) is { Phase: not DeepwaterRun.RunPhase.Ended }) await RunFailed(module, player, $"left ({reason})");
        });
        // Inventory 113 takes only Dredge items, through an open capsule window; a Dredge item goes nowhere else but the
        // main and expanded inventories (the client's own gate).
        GameEvents.InventoryRefusal.Add(id, (player, row, item) => row == DeepwaterExtraction.CapsuleRow
            ? DeepwaterExtraction.CapsuleRefusal(player, RunOf(player), row, item) : DeepwaterExtraction.DredgeRefusal(row, item));
        GameEvents.InventoryPick.Add(id, (player, pick) => DeepwaterExtraction.PickCapsule(player, RunOf(player), pick));
        GameEvents.InventoryPlace.Add(id, (player, place) => DeepwaterExtraction.PlaceCapsule(player, RunOf(player), place));
        GameEvents.InventoryItemAction.Add(id, (player, action) => DeepwaterExtraction.PlaceOnCapsuleItem(player, RunOf(player), action));
        // Inventory 113 changes only through the capsule's own pick, place and 0x0112 handlers above (an open, usable
        // capsule, under run.Gate): the sibling opcodes (split, currency use, socketing, stash/vendor/trade transfers)
        // leave it be.
        GameEvents.RowHoldsItems.Add(id, (_, row) => row == DeepwaterExtraction.CapsuleRow);
        // C→S 0x0112: Ctrl + click into or out of an open capsule.
        GameEvents.Packet(InstanceItems.ExtractionMoveId).Add(id, async (player, bytes) =>
        {
            if (RunOf(player) is not { } run || bytes.Length < InstanceItems.LeagueWindowMoveLength) return false;
            await DeepwaterExtraction.QuickMove(module, player, run, InstanceItems.ReadLeagueWindowMove(bytes));
            return true;
        });
        // The Drowning slow; the encounter buffs' chances (Craiceann's Call, Sailor's Lantern); final-lantern Adrenaline.
        GameEvents.PlayerStatSources.Add(id, (player, sources) =>
            DeepwaterUpgrades.PlayerStats(player, DeepwaterBuffs.PlayerStats(player, _light.WithSlow(player, sources))));
        // The Blessings of the Deep: modifiers like passives', and right-click removable.
        GameEvents.PlayerModifiers.Add(id, DeepwaterAltars.Modifiers);
        GameEvents.BuffCancel.Add(id, (player, buff) => DeepwaterAltars.Cancel(module, player, buff));
        // A refused move leaves the player here: the icons and stats of what an altar changed meanwhile are sent again.
        GameEvents.TransferFailed.Add(id, player => DeepwaterAltars.Show(module, player));
        // The Blessings of the Deep turn common currency into rarer as it drops.
        GameEvents.GroundItemPreparing.Add(id, DeepwaterAltars.Convert);
        // Craiceann's Call crabs; Act 1 Deepwater Fairgraves (1_1_9); Kishara's Rest Velka & Cressie (#30);
        // chart_rare_monsters_drop_dead_mans_sulphur (0-alloc when inactive).
        GameEvents.MonsterKilled.Add(id, async kill =>
        {
            await DeepwaterBuffs.Killed(kill);
            await DeepwaterFairgraves.OnMonsterKilled(module, kill);
            if (RunOf(kill.Player) is { } run)
            {
                await DeepwaterVelka.OnMonsterKilled(module, kill, run);
                if (kill.Monster.Rarity == MonsterRarity.Rare && run.HasAnyRareSulphur && run.CellRules is { } rules)
                {
                    int cell = run.CellIndex(kill.Monster.X, kill.Monster.Y);
                    if ((uint)cell < (uint)rules.Length && rules[cell].RareDropSulphur)
                        await DeepwaterLoot.AwardRareSulphur(module, kill.Player, run, cell);
                }
            }
        });
        // Minion, totem, trap, mine, and non-playerKill deaths emit GameEvents.Kill without MonsterKilled.
        GameEvents.Kill.Add(id, kill =>
        {
            if (kill.PlayerKill || kill.Monster.Rarity < MonsterRarity.Rare) return;
            var modMonster = global::Game.ModMonster(kill.Monster, kill.At);
            var payload = new MonsterKill(kill.Player, modMonster);
            if (kill.Monster.Rarity == MonsterRarity.Unique)
            {
                kill.Later(() => DeepwaterFairgraves.OnMonsterKilled(module, payload));
                if (RunOf(kill.Player) is { } bossRun)
                    kill.Later(() => DeepwaterVelka.OnMonsterKilled(module, payload, bossRun));
            }
            if (kill.Monster.Rarity == MonsterRarity.Rare
                && RunOf(kill.Player) is { HasAnyRareSulphur: true, CellRules: { } rules } run)
            {
                int cell = run.CellIndex(modMonster.X, modMonster.Y);
                if ((uint)cell < (uint)rules.Length && rules[cell].RareDropSulphur)
                    kill.Later(() => DeepwaterLoot.AwardRareSulphur(module, kill.Player, run, cell));
            }
        });
        // Per-cell map_experience_gain_+% on Charts and Voyages (0-alloc when inactive).
        GameEvents.Experience.Add(id, gain =>
        {
            if (RunOf(gain.Player) is { HasAnyExpBonus: true, CellRules: { } rules } run)
            {
                int cell = run.CellIndex(gain.Monster.X, gain.Monster.Y);
                if ((uint)cell < (uint)rules.Length && rules[cell].ExpFactor != 1.0)
                    gain.Experience = (uint)Math.Clamp(Math.Round(gain.Experience * rules[cell].ExpFactor), 0, uint.MaxValue);
            }
        });
        GameEvents.StateBuilding.Add(id, (player, json) =>
        {
            RunState(player, json);
            DeepwaterEncounters.State(player, json);
        });
        // The league's monsters' map-related drops, Cursed Ducat IIQ/IIR and unlocks, upgrade pieces, special-room Ducats
        // and the Golden Lantern stacks in a run; a Brinerot Plunder guard's Ducat; Sailor's Lantern's duplicated gold.
        GameEvents.Drops.Add(id, roll =>
        {
            if (RunOf(roll.Player) is { } run)
            {
                DeepwaterLoot.Drops(roll, run);
                DeepwaterCursedDucats.Drops(module, roll);
                if (roll.Monster.Rarity >= MonsterRarity.Rare)
                {
                    int cell = run.CellIndex(roll.Monster.X, roll.Monster.Y);
                    int roomId = cell >= 0 && cell < run.Board.Cells.Count ? run.Board.Cells[cell].Room : -1;
                    DeepwaterUpgrades.Drops(module, roll, run.Level, run.Voyage, roomId, DeepwaterLoot.IsSpecialRoom(roomId));
                }
            }
            DeepwaterEncounters.Drops(roll);
            DeepwaterBuffs.Drops(module, roll);
        });
        GameEvents.ChestsOpened.Add(id, async (player, at, radius) =>
        {
            if (RunOf(player) is { } run) await DeepwaterLoot.OpenNear(module, player, run, at, radius);
            await DeepwaterEncounters.OpenNear(module, player, at, radius);
        });
        // Sovereign below-deck stash click-swap (returns false so Game.OpenStash/OpenGuildStash opens it natively);
        // the run's chests, interactables, capsules, ArenaTeleporter & VelkaDescensionObject; encounters; deck; rowboat.
        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            if (IsOnDeck(player) && DeepwaterProgression.PickHubStash(player, use.TargetId)) return false;
            if (RunOf(player) is { } run && (await DeepwaterLanterns.ClaimTransfer(player, run, use, at)
                || await DeepwaterLoot.Use(module, player, run, use, at)
                || await DeepwaterExtraction.Use(module, player, run, use, at)
                || await DeepwaterVelka.Use(module, player, run, use, at))) return true;
            if (await DeepwaterEncounters.Use(module, player, use, at) || await UseDeck(module, player, use, at)) return true;
            var modPlayer = PlayerOf(player);
            if (!_states.TryGetValue(modPlayer, out var state) || state.Boat == 0 || use.TargetId != state.Boat) return false;
            // The client offers the boat only after Valerie's introduction; an early click is refused quietly.
            if (!ClientHasQuestFlag(player, IntroductionSeen)) return true;
            var world = WorldOf(player);
            if (await world.WalkUpTo(state.BoatAt.X, state.BoatAt.Y, state.BoatReach, at))
                await TravelToHub(player, "The Coast's rowboat");
            return true;
        });
    }

    static async Task TravelToHub(Player player, string reason)
    {
        if (AreaTransitionCatalog.HashOf(HubId) is not { } hash) return;
        await ChangeArea(player, new PendingTransfer(hash, 0, false, AtSpawn: true)
        {
            TransitionType = InstanceTransfer.TransitionWaypoint,
        }, reason);
    }

    // The rowboat where the Deepwater Coast's toisland.arm places it, as the real server's object (Transitionable state 1;
    // its StateMachine's defaults). The quest engine does not write StateMachine objects, so the module creates it.
    async Task SpawnRowboat(IModuleContext module, Player player)
    {
        var modPlayer = PlayerOf(player);
        var state = _states.GetOrCreateValue(modPlayer);
        state.Boat = 0;
        if (modPlayer.AreaId != Coast) return;
        var at = new QuestObjectTypes.AreaPlacements(Coast, player.Seed, []).Of(Rowboat).FirstOrDefault();
        if (at is null) return;   // the Coast's other variants
        var states = ObjectTypes.All().Where(t => t.Type == Rowboat).Select(t => ObjectTypes.StateMachine(t.Row, ObjectTypes.SharedStates())).FirstOrDefault();
        if (QuestObjectTypes.Find(Rowboat) is not { } info || states is null || !QuestObject.CanSerialize(info.Components, true))
        {
            module.Log($"{modPlayer.Character}: the rowboat's components are not written ({string.Join(", ", QuestObjectTypes.Find(Rowboat)?.Components ?? [])})");
            return;
        }
        uint id = player.TakeObjectId();
        var blob = new QuestObject(at.X, at.Y, info.Components, at.Rotation, at.Z, info.Model ?? (info.OwnModel ? null : at.Model)) { StateMachine = states }.Blob();
        if (!await global::Game.SendWorldCreate(modPlayer, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(Rowboat), blob),
            $"0x02bb Deepwater rowboat 0x{id:x} at ({at.X}, {at.Y})")) return;
        await global::Game.SendWorldRecord(modPlayer, id, InstanceProtocol.EnterWakeZone(id));
        (state.Boat, state.BoatAt, state.BoatReach) = (id, (at.X, at.Y), info.Size + 2);
    }
}
