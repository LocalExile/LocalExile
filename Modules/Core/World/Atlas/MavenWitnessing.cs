using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Real Maven Witnessing, Invitation UI (<c>0x7b 0x52</c> / <c>C→S 0x0298</c>), <c>MavenHub</c> ("The Maven's
/// Crucible") encounter flow, and <c>MavenBoss</c> ("The Maven's Game", Ruleset 112) progression.
/// </summary>
public static class MavenWitnessing
{
    public const string WitnessedDataKey = "atlas.mavenWitnessed";
    public const string MavenHubAreaId = "MavenHub";
    public const string MavenBossAreaId = "MavenBoss";
    public const string MavenObserverNpcId = "Metadata/NPC/Epilogue/MavenBossObserver";
    public const string MavenSpeakerNpcId = "Metadata/NPC/Epilogue/Maven";
    public const string CrucibleDeviceType = "Metadata/Terrain/EndGame/MapAtlasMaven/Objects/MavenBossRushObject";
    public const string CrescentSplinterId = "Metadata/Items/MapFragments/CurrencyMavenKeyFragment";
    public const string MavenWritId = "Metadata/Items/MapFragments/CurrencyMavenKey";
    public const string MavenBossVariety = "Metadata/Monsters/MavenBoss/TheMaven";
    public const string MavenBrainBossVariety = "Metadata/Monsters/MavenBoss/MavenBrainBoss";

    /// <summary>S→C 0x007b screen kind for <c>MavenInvitationMapDeviceScreen</c> (<c>0x140dcbb20</c>).</summary>
    public const byte MavenInvitationUiKind = 0x52;

    /// <summary>Rulesets.dat row 112 (<c>MavenBossFightRules</c>): handles S→C 0x001e ring strings and 0x02c9 sub-ids 0,1,2.</summary>
    public const byte MavenBossRulesetRow = 112;
    static readonly string[] PercentChanceClampedInputs = ["raw_pct"];

    /// <summary>S→C 0x001e ruleset string event opcode (<c>0x1421a44a0</c>).</summary>
    public const ushort RulesetEventId = 0x001e;

    /// <summary>BuffDefinitions rows of her help (<c>maven_boss_heal</c>, <c>maven_quick_guard</c>).</summary>
    public const ushort MavenBossHealBuffRow = 1772, MavenQuickGuardBuffRow = 1789;

    public const int LqfAtlasReady = 1019;
    public const int LqfCompletedAnyMavenFight = 374;
    public const int LqfVoidQuestUnlocked = 426;
    public const int LqfMavenWritUnlocked = 884; // MavenBossQuest
    public const int LqfMavenBossUnlocked = 1075;
    public const int LqfMavenVoidstoneUnlocked = 219;

    // MavenBossRushObject wire components: Positioned(0), BaseEvents(1), Animated(2), InteractionAction(3), StateMachine(4).
    // Preload(5) writes zero wire bytes, so StateMachine sits at component index 4.
    static readonly string[] CrucibleDeviceComponents =
        ["Positioned", "BaseEvents", "Animated", "InteractionAction", "StateMachine"];
    const byte CrucibleStateMachineComponentIndex = 4;
    const int CrucibleDeviceReach = 8;
    const string CrucibleReleaseArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/monster_spawn_direction/spawnDirection.ao";
    // MiscObjects 1118 MavenStasisPod (StasisPod.ot: BaseEvents, Positioned, Animated stasis_pod.ao idle_stasis, Transitionable
    // whose step plays fadeout and pod_fadeout.epk). The bosses wait inside one each until they break out.
    const string StasisPodType = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/stasis_pod/StasisPod";
    static readonly string[] StasisPodComponents = ["Positioned", "BaseEvents", "Animated", "Transitionable"];
    const byte StasisPodTransitionableIndex = 3;
    // stasispod.sm's BoundingBox half-extent (148.764): the orb is a sphere of this radius in world units around its origin.
    const float StasisPodRadiusWorld = 148.764f;
    // Estimated: how much of the orb's width a held boss may take. In a retail clip every boss fills about half to 60% of
    // its orb, and a giant (Arakaali) is drawn about as big as the rest, so the client shrinks nothing on its own.
    const float HeldBossFillOfOrb = 0.6f;
    // The entity's front is local -Y (the facing rule, and the rig's aux_line). monster_stasis.mat's cosmic_fade
    // (02.TimeScale 0.5, 03.Mask -2..2, 04.UnitMulti 100, transition length 40; its local_dir 0 -1 0 is the way the mask
    // sweeps) hides every pixel of the held boss within 200 + 40 / 2 world units of its entity on the +Y side, behind it,
    // once its 2 s ramp ends; cosmic_morph draws the body stasis_orb_offset world units behind the entity, on that same
    // +Y side. So the boss stands in front of its orb, its back to it, its body drawn back inside the orb: this far, plus
    // how far the fitted body reaches along that line from its origin (HeldBossFit's Reach), so none of it is hidden.
    const float StasisFadeReachWorld = 220f;
    // Not a client value: a fitted model is at most HeldBossFillOfOrb of the orb wide, so a middle or a reach farther
    // than this from its origin means a broken BoundingBox, and the boss is placed as one without a model.
    const float HeldBossFitLimitWorld = 4 * StasisPodRadiusWorld;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (float Fit, float MiddleUp, float Reach)> HeldBossFits =
        new(StringComparer.OrdinalIgnoreCase);
    // BuffVisuals 1533 maven_stasis_monster_emerge (monster_emerge.epk), preloaded by MavenBossRushObject.ot: the break-out
    // on the boss, shown on a visual_display_buff (BuffDefinitions 358, hidden from the buff bar) for the moment it takes.
    const ushort StasisEmergeVisual = 1533;
    const string VisualDisplayBuff = "visual_display_buff";
    // monster_emerge.epk's pass (ms.mat) runs cosmic_morph and cosmic_fade at 02.TimeScale 0.5: a 2 s ramp.
    const double StasisEmergeSeconds = 2.0;
    // Fallback only, estimated: how far from the centre, in cells, the bosses wait when the arena has no "boss" points.
    // MavenHub's hub.arm puts its 12 "boss" points about 100 cells out, well clear of the machine (hull ~12 cells).
    const int CrucibleRingRadius = 96;
    // How far around the start of a held boss's line to look for floor that fits it when the line itself has none.
    const int CrucibleFloorSearchCells = 20;
    // hub.arm (metadata/terrain/endgame/mapatlasmaven/rooms/hub.arm): the 12 room points named "boss", a ring around the
    // centrepiece. Each waiting boss gets one, spread evenly when there are fewer bosses than points; with more, an even
    // ring at their distance instead (PrepareCrucibleBosses).
    const string CrucibleBossPoint = "boss";
    /// <summary>Client stats for a boss waiting in its pod: no hover outline, name, life bar or target (Legion's frozen
    /// shells' set, plus disable_highlight: in a retail clip a held boss shows no outline or name under the cursor).
    /// maven_boss_stasis grants is_hidden_monster too, but the client shows the boss's bar without the stat sent.</summary>
    static readonly (uint Key, int Value)[] HeldBossStats =
        [(Stat.HideMiniLifeBar, 1), (Stat.VirtualIsHiddenMonster, 1), (Stat.IgnoredByEnemyTargetSelection, 1),
            (Stat.DisableHighlight, 1)];
    static readonly (uint Key, int Value)[] FreedBossStats =
        [(Stat.HideMiniLifeBar, 0), (Stat.VirtualIsHiddenMonster, 0), (Stat.IgnoredByEnemyTargetSelection, 0),
            (Stat.DisableHighlight, 0)];
    // spawnDirection.ao's line runs 100 world units forward (socket aux_fwdpt 0 -100 -100); a cell is 250/23 world units
    // (the terrain and art scale, as in DoedreCurseZones).
    const float SpawnDirectionLengthWorld = 100f;
    // A line goes once it has played: monster_spawn_direction/spawndirection.amd plays once for 2000 ms.
    const double SpawnDirectionSeconds = 2.0;
    const float WorldUnitsPerCell = 250f / 23f;
    // A faded pod goes once its fadeout has played: stasis_pod/mb/rig.amd's fadeout runs 2000 ms.
    const double StasisPodFadeSeconds = 2.0;

    static readonly Regex OpenMavenInvitationRegex =
        new(@"open_maven_invitation\s+(\w+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Pre-allocated transient AreaQuestFlags arrays (zero allocation on hot path).
    static readonly string[] FlagsNone = [];
    static readonly string[] FlagsMavenBossArea = ["SeenMavenBoss"];
    static readonly string[] FlagsAtlasPortalsOpen = ["AtlasMavenTemp", "MavenPortalsOpen"];
    static readonly string[] FlagsVoidPortalsOpen = ["AtlasMavenVoidTemp", "MavenPortalsOpen"];
    static readonly string[] FlagsHubAtlasReady = ["AtlasMavenTemp", "InMavenHubArea"];
    static readonly string[] FlagsHubAtlasReadyOwner = ["IsMapOwner", "AtlasMavenTemp", "InMavenHubArea"];
    static readonly string[] FlagsHubAtlasStarted = ["AtlasMavenTemp", "InMavenHubArea", "MavenFightStarted"];
    static readonly string[] FlagsHubAtlasStartedOwner = ["IsMapOwner", "AtlasMavenTemp", "InMavenHubArea", "MavenFightStarted"];
    static readonly string[] FlagsHubAtlasComplete = ["AtlasMavenTemp", "InMavenHubArea", "MavenFightStarted", "MavenFightComplete"];
    static readonly string[] FlagsHubAtlasCompleteOwner = ["IsMapOwner", "AtlasMavenTemp", "InMavenHubArea", "MavenFightStarted", "MavenFightComplete"];
    static readonly string[] FlagsHubVoidReady = ["AtlasMavenVoidTemp", "InMavenHubArea"];
    static readonly string[] FlagsHubVoidReadyOwner = ["IsMapOwner", "AtlasMavenVoidTemp", "InMavenHubArea"];
    static readonly string[] FlagsHubVoidStarted = ["AtlasMavenVoidTemp", "InMavenHubArea", "MavenFightStarted"];
    static readonly string[] FlagsHubVoidStartedOwner = ["IsMapOwner", "AtlasMavenVoidTemp", "InMavenHubArea", "MavenFightStarted"];
    static readonly string[] FlagsHubVoidComplete = ["AtlasMavenVoidTemp", "InMavenHubArea", "MavenFightStarted", "MavenFightComplete"];
    static readonly string[] FlagsHubVoidCompleteOwner = ["IsMapOwner", "AtlasMavenVoidTemp", "InMavenHubArea", "MavenFightStarted", "MavenFightComplete"];

    static Dictionary<string, int?[]> _mavenDialogs = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<ushort, (string AreaId, string Name, IReadOnlyList<string> FinalBosses)> _worldAreasByHash = [];
    static Dictionary<string, (string[] Counted, string[] Won)> _invitationAchievements = [];
    static HashSet<ushort> _voidWitnessAreaHashes = [];
    static Dictionary<ushort, ushort> _standInWitnessByArea = [];
    static Dictionary<string, ushort> _standInWitnessByBoss = [];
    static Dictionary<string, string> _arenaIdByKey = new(StringComparer.Ordinal);
    static Dictionary<string, List<string>> _arenaIdsByName = new(StringComparer.Ordinal);

    /// <summary>One of her heals or guards on a boss, until it ends. <see cref="Shown"/> is set, under the map
    /// state's lock, when its <c>0x01c1</c> passes a carrier's send gate: only a shown buff gets a <c>0x01c2</c>, and
    /// a buff whose entry is gone before then is never sent.</summary>
    sealed class HelpEffect(double until, uint target, SpawnedMonster monster, ushort buffInstance, string statsKey)
    {
        public readonly double Until = until;
        public readonly uint Target = target;
        public readonly SpawnedMonster Monster = monster;
        public readonly ushort BuffInstance = buffInstance;
        public readonly string StatsKey = statsKey;
        public bool Shown;
    }

    sealed class MapWitnessState
    {
        public bool FirstWitness;
        public bool SpectatorSpawned;
        public uint SpectatorId;
        // Whose death earns a witness: the map's own boss, and its citadel's Conqueror (his stand-in area, 0 for none).
        public bool WitnessesMap;
        public ushort ConquerorWitness;
        public bool Active => WitnessesMap || ConquerorWitness != 0;
        public uint BossId;
        public int BossSearchVersion = -1;
        public int BossPhase;
        // Her help to the watched boss: when she may act next, each skill's next ready time, her heals on that boss
        // so far and the effects still running.
        public double NextHelpAt = double.NegativeInfinity;
        public readonly Dictionary<string, double> HelpReadyAt = new(StringComparer.Ordinal);
        public int HealCasts;
        public uint HealTarget;
        public long HelpGeneration;
        public readonly List<HelpEffect> HelpEffects = [];
        public bool ExtraBossesSpawned;
        public bool Completed;
    }

    // Everything here is read and written under Gate, with these exceptions, which other tasks read without it: the
    // volatile flags and DeviceId (written under the gate, or to true only for the two "waiting" flags), the retry
    // times (Volatile), Reward, LootPutDown and LootShowing (interlocked), CompletedPeers and LootUnshown (each its own
    // lock).
    // SaveLock orders the writes of the saved state. Center, Fight and AreaLevel are written once, by the first set-up
    // (an entry, or the first hub tick after a module reload) under the gate before it sets Initialized and makes the
    // device, and only read after.
    // The lists and the release and count times are read and written under the gate only. WipeAnnouncedAt has its own
    // lock (the state), taken by the deaths that announce a wipe.
    internal sealed class CrucibleState(InstanceState instance)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        // The instance this state belongs to, for the retirement a gate holder runs when the module unloads under it.
        public readonly InstanceState Instance = instance;
        // Set once the module's unload has taken off what this state put in the area.
        public volatile bool Retired;
        // The fight, its bosses, the area level and the arena's middle are decided: once, by the first entry.
        public volatile bool Initialized;
        public MapBossFights.Invitation? Fight;
        public volatile uint DeviceId;
        public (int X, int Y) Center;
        public volatile bool Started;
        public volatile bool Completed;
        // The device's reward: RewardUndecided until a completion has settled whether anyone earned it (not claimable
        // meanwhile), then RewardClaimable or RewardNone, and RewardNone once claimed. Moved only by compare-and-swap,
        // so the completion's settle (outside the gate, so the hub tick's completion never waits) and the claim (under
        // it) cannot undo each other.
        public int Reward;
        public bool RewardClaimed => Volatile.Read(ref Reward) != RewardClaimable;
        public HashSet<uint> BossIds = [];
        // Bosses the hub tick's count took off BossIds before their kill reached the kill handler; under the gate.
        public readonly HashSet<uint> CountedDead = [];
        public List<string> PendingBosses = [];
        // The bosses still waiting in their stasis pods, by slot: the boss, its entrance grace, its pod and where the pod
        // stands (behind the boss, at least the stasis fade's reach plus its body's away).
        public readonly Dictionary<int, (uint Id, bool Grace, uint Pod, (int X, int Y) Orb)> StagedBosses = [];
        // The spawnDirection lines and the faded pods, removed by the hub tick when they end, whoever is in the area then.
        public readonly List<CampaignBossHelpers.TimedEffect> ReleaseEffects = [];
        // Bosses breaking out: kept from harm until the emerge ends, then their own entrance grace comes back.
        public readonly List<(uint Id, bool Grace, double Ends)> Emerging = [];
        public bool Planned;
        // Decided by the click under the gate: the opening release is still owed (it waits for someone in the arena),
        // and whether it frees every boss at once (the keystone or an invitation mod) instead of 3.
        public volatile bool OpeningPending;
        public bool ReleaseAll;
        // Where the last boss seen dead fell, for the reward; under the gate.
        public (int X, int Y)? LastDeathAt;
        // Set by each break-out from the arena's own clock; infinite until the opening.
        public double NextReleaseAt = double.PositiveInfinity;
        // When the hub tick next counts the bosses (a kill it never heard of, a boss that died unseen).
        public double NextSurveyAt;
        // The completion's loot (splinters, Void3's Cortex) is still to drop, at LootAt: set with Completed and taken by
        // the drop under the gate, so a completion whose arena emptied before its drop leaves it (LootWaiting) to the next
        // hub tick.
        public volatile bool LootOwed;
        public volatile bool LootWaiting;
        // The owed loot once rolled: rolled once, and each item leaves the list as it reaches the ground, so a retry after a
        // failure puts down only what is left, with the same rolls. Under the gate.
        public List<(WorldItemObject Ground, string Log)>? OwedLoot;
        // How many of the owed items reached the ground, kept with the fight's end (SaveCrucible): the ground outlasts
        // the module and the rolled list does not, so a drop taken up again after a reload skips that many of its new
        // roll instead of dropping them twice.
        public int LootPutDown;
        // 1 while a pass of ShowCrucibleLoot runs (interlocked): two passes that both looked before either create had
        // reached the area's records would send two creates for one item.
        public int LootShowing;
        // Items put down whose create the area's records do not hold yet (ShowCrucibleLoot), under its own lock and
        // kept with the fight's end: an item on the ground and not in the records is one no player is ever shown.
        public readonly List<(uint Id, string Log)> LootUnshown = [];
        // Orders the writes of the fight's end to the instance (SaveCrucible).
        public readonly object SaveLock = new();
        // A device state send the hub tick's completion could not make (the gate was taken): the next tick makes it.
        public volatile bool DeviceSyncWaiting;
        // A tick's retry of the loot or the device send that threw: not tried again before this (arena time), and logged
        // once per state, so a failure that keeps coming back neither floods the log nor holds up the rest of the tick.
        public double LootRetryAt, DeviceSyncRetryAt, SetUpRetryAt;
        public volatile bool LootFailureLogged, DeviceSyncFailureLogged;
        // The device's create went out (CreateForArena), so an entry sends it its state instead of a second create. A
        // framed create reaches the area's objects only at the frame's end, so two entries in one frame cannot tell by
        // those. Written under the gate; cleared with the device. The hub tick reads it outside the gate.
        public volatile bool DeviceCreated;
        public (int X, int Y) LootAt;
        // Who has had the completion's flags or the claim's: locked on itself (the completion and the claim both add).
        public readonly HashSet<string> CompletedPeers = new(Saves.SaveNames);
        public byte AreaLevel = 73;
        // When the last wipe was announced: the last two deaths of a party can both see nobody alive.
        public double WipeAnnouncedAt = double.NegativeInfinity;
    }

    const int RewardUndecided = 0, RewardClaimable = 1, RewardNone = 2;

    // The instance's own state (InstanceState.ContentState), which a reload of the module keeps.
    const string SavedCrucibleKey = "Maven/crucible";

    /// <summary>Writes how a finished fight stands to its instance: the reward, the loot still owed, where it drops,
    /// how much of it is down, which of those items no player has been shown yet, and which fight it was (without a
    /// planned fight or an invitation item it is the Atlas fight of whoever sets the arena up, and after a reload that
    /// may be another player). The state itself goes with the
    /// module (<see cref="RetireCrucible"/>), so without this a reload forgot the unclaimed reward and the owed loot,
    /// and the next entry staged the finished fight again.
    /// Called after every change to one of these, from under the gate or not: each call writes what it reads under
    /// one lock, so the last one in always leaves the latest. Nothing is written for a fight still under way (a reload
    /// stages that anew, as before) nor once the state is retired, whose fields the retirement has emptied.</summary>
    static void SaveCrucible(CrucibleState state)
    {
        lock (state.SaveLock)
        {
            if (!state.Completed) return;
            string unshown;
            lock (state.LootUnshown)
                unshown = state.LootUnshown.Count == 0 ? "-" : string.Join(',', state.LootUnshown.Select(e => e.Id));
            string saved = string.Join(' ', Volatile.Read(ref state.Reward), state.LootOwed ? 1 : 0,
                state.LootAt.X, state.LootAt.Y, Volatile.Read(ref state.LootPutDown), unshown, state.Fight?.Id ?? "-");
            // Retired is set before the retirement empties the fields: not retired here, they were read whole.
            if (!state.Retired) state.Instance.ContentState[SavedCrucibleKey] = saved;
        }
    }

    /// <summary>Takes up a fight this instance had finished under an earlier load of the module
    /// (<see cref="SaveCrucible"/>): over, nothing to stage, the reward as it stood (one still undecided is claimable:
    /// the claim grants the first-clear reward only to a player missing its flag) and the owed loot left to the hub
    /// tick. A saved state that cannot be read is a finished fight too, with nothing left to give: set up as new, a
    /// fight already won would be fought and paid again. Under the gate, before the state is marked initialized.</summary>
    static void RestoreCrucible(CrucibleState state)
    {
        if (!state.Instance.ContentState.TryGetValue(SavedCrucibleKey, out var saved)) return;
        string[] f = saved.Split(' ');
        var unshown = new List<(uint Id, string Log)>();
        if (f.Length != 7 || !int.TryParse(f[0], out int reward) || !int.TryParse(f[2], out int x)
            || !int.TryParse(f[3], out int y) || !int.TryParse(f[4], out int putDown)
            || f[5] != "-" && !f[5].Split(',').All(t =>
            {
                if (!uint.TryParse(t, out uint id)) return false;
                unshown.Add((id, $"Maven Crucible loot 0x{id:x} shown after a module reload"));
                return true;
            }))
        {
            Console.WriteLine($"[maven] Crucible state kept on the instance is not readable, the fight is taken up as finished with nothing owed: '{saved}'");
            state.Fight = null;
            state.AreaLevel = CrucibleAreaLevel(null);
            state.PendingBosses = [];
            Volatile.Write(ref state.Reward, RewardNone);
            state.Started = true;
            state.Completed = true;
            return;
        }
        bool owed = f[1] == "1";
        // The fight that was fought, not the one the set-up worked out from whoever came first after the reload: a
        // fight saved as none stays none, so the claim marks no fight a party member happens to stand at.
        state.Fight = f[6] == "-" ? null : MapBossFights.Current?.InvitationById(f[6]);
        state.AreaLevel = CrucibleAreaLevel(state.Fight);
        state.PendingBosses = [];
        state.LootAt = (x, y);
        Volatile.Write(ref state.LootPutDown, Math.Max(0, putDown));
        state.OwedLoot = null;
        lock (state.LootUnshown) { state.LootUnshown.Clear(); state.LootUnshown.AddRange(unshown); }
        state.LootOwed = owed;
        state.LootWaiting = owed || unshown.Count > 0;
        Volatile.Write(ref state.Reward, reward == RewardNone ? RewardNone : RewardClaimable);
        state.Started = true;
        state.Completed = true;
        Console.WriteLine($"[maven] Crucible taken up as finished after a module reload: reward {(reward == RewardNone ? "none left" : "claimable")}, loot {(owed ? "still owed" : unshown.Count > 0 ? $"down, {unshown.Count} item(s) still to show" : "dropped")}");
    }

    sealed record SpawnedSpectator(GameArea Area, int Epoch, uint SpectatorId);
    static readonly ConditionalWeakTable<InstanceState, MapWitnessState> MapStates = new();
    static readonly ConditionalWeakTable<InstanceState, CrucibleState> CrucibleStates = new();
    static readonly ConditionalWeakTable<Player, SpawnedSpectator> SpawnedSpectators = new();

    // Set when the module unloads: an area tick may still run until its handlers go, and must not help a boss then.
    static volatile bool _unloaded;
    // One delegate per load: the hook clear compares by reference.
    static readonly Func<ushort, bool> WitnessHook = IsVoidWitnessArea;

    /// <summary>When the Atlas module unloads: drops its witness hook, empties per-player spectator state and ends
    /// her help to every boss.</summary>
    public static void ClearTables()
    {
        _unloaded = true;
        // The Game module outlives this one: its hook would keep this load's assembly alive. Only this load's own hook
        // goes, in case the next load already set its own (one atomic compare, so a hook set in between stays).
        Interlocked.CompareExchange(ref global::Game.IsMavenWitnessableSpecialArea, null, WitnessHook);
        SpawnedSpectators.Clear();
        // Her heal and guard live on Gateway monsters, which outlast this module: take them off before the tables go.
        foreach (var (_, state) in MapStates)
            lock (state)
            {
                foreach (var effect in state.HelpEffects) effect.Monster.RemoveTemporaryStats(effect.StatsKey);
                state.HelpEffects.Clear();
            }
        foreach (var (_, state) in CrucibleStates)
        {
            // One state failing must not leave the others' bosses and pods behind.
            try { RetireCrucibleOnUnload(state); }
            catch (Exception ex) { Console.WriteLine($"[maven] Crucible unload cleanup failed: {ex}"); }
        }
    }

    /// <summary>A Crucible's monsters and objects live in the area, which outlasts this module, while its state goes with
    /// the module: the next load stages the fight anew on entry (a finished one it takes up as finished,
    /// <see cref="RestoreCrucible"/>). When the gate is free, retires the state at once; when a
    /// holder keeps it (a staging or a break-out still awaiting its sends), leaves the state alone without waiting: that
    /// holder sees <see cref="_unloaded"/> (set before this try) when it lets the gate go and retires the state then, with
    /// whatever it made meanwhile (<see cref="ReleaseCrucibleGate"/>).</summary>
    static void RetireCrucibleOnUnload(CrucibleState state)
    {
        if (state.Gate.Wait(0)) ReleaseCrucibleGate(state);
    }

    /// <summary>Lets the state's gate go. Once the module has unloaded, first takes off what this load put in the area
    /// (the bosses still in their pods, the pods, the lines, the device, and the bosses of a fight under way) so nothing
    /// stays held or doubled, and gives a boss breaking out its own grace back. Every holder of the gate releases it here,
    /// so the retirement runs once, under the gate, after the last holder's creates.</summary>
    static void ReleaseCrucibleGate(CrucibleState state)
    {
        try
        {
            if (_unloaded && !state.Retired) RetireCrucible(state);
        }
        catch (Exception ex) { Console.WriteLine($"[maven] Crucible unload cleanup failed: {ex}"); }
        finally { state.Gate.Release(); }
        // The unload may have tried the gate between this holder's check and its release, found it taken and left the
        // state to this holder: look once more. Whoever takes the gate then retires it, once (Retired is set under it).
        if (_unloaded && !state.Retired && state.Gate.Wait(0)) ReleaseCrucibleGate(state);
    }

    /// <summary>The retirement itself; under the state's gate.</summary>
    static void RetireCrucible(CrucibleState state)
    {
        state.Retired = true;
        var monsters = state.StagedBosses.Values.Select(staged => staged.Id).ToList();
        var objects = state.StagedBosses.Values.Where(staged => staged.Pod != 0).Select(staged => staged.Pod)
            .Concat(state.ReleaseEffects.Select(fx => fx.Id)).ToList();
        if (state.DeviceId != 0) objects.Add(state.DeviceId);
        // Nothing sends to the device once it is gone (a start or a completion still finishing its sends).
        state.DeviceId = 0;
        state.DeviceCreated = false;
        if (state.Started && !state.Completed) monsters.AddRange(state.BossIds);
        var emerging = state.Emerging.ToArray();
        state.StagedBosses.Clear();
        state.ReleaseEffects.Clear();
        state.Emerging.Clear();
        state.BossIds.Clear();
        state.CountedDead.Clear();
        state.LootOwed = false;
        state.LootWaiting = false;
        state.OwedLoot = null;
        state.DeviceSyncWaiting = false;
        state.Completed = true;
        var instance = state.Instance;
        void Retire(GameArea area)
        {
            foreach (var (id, grace, _) in emerging)
                if (FindCrucibleBoss(area, id, out var boss)) EndEmergeGrace(boss, grace);
            CampaignBossHelpers.RetireMonsters(area, instance.World, monsters);
            // A boss out of the area's monsters for a while (dormant) is still the fight's: retired the same way.
            foreach (uint id in monsters)
            {
                if (!area.DormantRoster.Remove(id, out var dormant)) continue;
                dormant.NoRewards = true;
                dormant.Dead = true;
                dormant.Life = 0;
                dormant.Aggro = false;
                dormant.ActionGeneration++;
                // As RetireMonsters does for a live one: no pending action or aura carrier left behind.
                global::Game.ForgetMonsterAction(area, dormant);
                global::Game.ClearMonsterAuraCarrier(area, dormant);
                instance.World.MonsterOrigins.TryRemove(id, out _);
                area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
            }
            ArenaHazards.RetireObjects(area, [.. objects]);
        }
        var world = instance.World.Area;
        if (world.Driven && !world.Owned) world.Defer(Retire);
        else Retire(world);
    }

    internal static CrucibleState? CrucibleStateOf(Player player) =>
        player.Instance is { } instance && CrucibleStates.TryGetValue(instance, out var state) ? state : null;

    /// <summary>Loads <c>MavenDialog</c>, the arena copies of bosses, <c>WorldAreas</c> boss mappings (a boss with
    /// several forms once), the <c>MavenFights</c> achievements, and the <c>Void1..6</c> witness hashes with the real
    /// areas that stand in for them.</summary>
    public static void LoadData()
    {
        _unloaded = false;
        var environment = ClientTables.TableOrEmpty("Environments").FirstOrDefault(r => r.Text("Id") == "MavenBossFight");
        fightEnvironment = environment.Table is not null ? checked((ushort)environment.Index) : null;
        var dialogs = new Dictionary<string, int?[]>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("MavenDialog"))
        {
            foreach (var row in ClientTables.Table("MavenDialog"))
            {
                if (row.Text("Id") is not { Length: > 0 } id) continue;
                dialogs[id] =
                [
                    row.IntOrNull("TextAudioT1"),
                    row.IntOrNull("TextAudioT2"),
                    row.IntOrNull("TextAudioT3"),
                    row.IntOrNull("TextAudioT4"),
                    row.IntOrNull("TextAudioT5"),
                    row.IntOrNull("TextAudioT6"),
                ];
            }
        }
        _mavenDialogs = dialogs;

        var varieties = new Dictionary<int, (string Id, string Name)>();
        if (ClientTables.Has("MonsterVarieties"))
        {
            int idx = 0;
            foreach (var v in ClientTables.Table("MonsterVarieties"))
                varieties[idx++] = (v.Text("Id") ?? "", v.Text("Name") ?? "");
        }
        var arenaIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var arenaIdsByName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (id, varietyName) in varieties.Values)
        {
            string arenaKey = ArenaKey(id);
            arenaIds.TryAdd(arenaKey, id);
            if (varietyName.Length > 0 && arenaKey.EndsWith("standalone", StringComparison.Ordinal))
                (arenaIdsByName.TryGetValue(varietyName, out var named) ? named : arenaIdsByName[varietyName] = []).Add(id);
        }
        _arenaIdByKey = arenaIds;
        _arenaIdsByName = arenaIdsByName;

        var areasByHash = new Dictionary<ushort, (string AreaId, string Name, IReadOnlyList<string> FinalBosses)>();
        var areaLevels = new Dictionary<ushort, int>();
        if (ClientTables.Has("WorldAreas"))
        {
            foreach (var a in ClientTables.Table("WorldAreas"))
            {
                if (a.IntOrNull("HASH16") is not int hashInt || hashInt <= 0) continue;
                ushort hash = (ushort)hashInt;
                string areaId = a.Text("Id") ?? "";
                string name = a.Text("Name") ?? areaId;
                var listed = a.Ints("Bosses_MonsterVarietiesKeys")
                    .Select(b => varieties.GetValueOrDefault(b, (Id: "", Name: "")))
                    .Where(v => v.Id.Length > 0)
                    .ToList();
                // A boss listed in several forms counts once, as its last form.
                var bosses = listed
                    .Where((v, i) => !EarlierBossForms.Contains(v.Id)
                        && !listed.Skip(i + 1).Any(later => later.Name.Length > 0 && later.Name == v.Name))
                    .Select(v => v.Id)
                    .ToList();
                if (areasByHash.TryAdd(hash, (areaId, name, bosses)))
                    areaLevels[hash] = a.IntOrNull("AreaLevel") ?? 0;
            }
        }
        _worldAreasByHash = areasByHash;

        // MavenFights.Achievements1 (every fight: 30 invitations completed with at least 5 explicit mods) and
        // Achievements2 (one per named fight, completed with at least 70% item quantity): see InvitationRolls.
        var achievementIds = ClientTables.TableOrEmpty("AchievementItems").Select(r => r.Text("Id") ?? "").ToList();
        var invitationAchievements = new Dictionary<string, (string[] Counted, string[] Won)>(StringComparer.Ordinal);
        string[] AchievementIds(IEnumerable<int> rows) =>
            [.. rows.Where(r => r >= 0 && r < achievementIds.Count).Select(r => achievementIds[r])
                .Where(id => id.Length > 0)];
        foreach (var row in ClientTables.TableOrEmpty("MavenFights"))
            if (row.Text("Id") is { Length: > 0 } fightId)
                invitationAchievements[fightId] =
                    (AchievementIds(row.Ints("Achievements1")), AchievementIds(row.Ints("Achievements2")));
        _invitationAchievements = invitationAchievements;

        var voidHashes = new HashSet<ushort>();
        if (MapBossFights.Current is { } fights)
        {
            foreach (var inv in fights.Invitations)
                if (inv.IsVoid)
                    voidHashes.UnionWith(inv.WitnessAreaHashes);
        }
        _voidWitnessAreaHashes = voidHashes;
        // Built whole, then swapped in: an out parameter on the field would show readers a half-filled table.
        var standInByArea = StandInWitnessAreas(voidHashes, areasByHash, areaLevels, out var standInByBoss);
        _standInWitnessByBoss = standInByBoss;
        _standInWitnessByArea = standInByArea;
        // Published with a release write, as the unload clears it with an atomic compare: readers see the tables whole.
        Volatile.Write(ref global::Game.IsMavenWitnessableSpecialArea, WitnessHook);
    }

    /// <summary>Earlier forms whose last form goes by another name, so the names do not show that they are one boss:
    /// God's Chosen (The Hallowed Husk), Barthol, the Pure (the Corruptor), Pileah, Corpse Burner (Burning Corpse).
    /// </summary>
    static readonly HashSet<string> EarlierBossForms = new(StringComparer.Ordinal)
    {
        "Metadata/Monsters/Pope/PopeMapBoss2",
        "Metadata/Monsters/Axis/Cleric/BlackguardClericPureBossMap",
        "Metadata/Monsters/MotherOfFlames/MotherOfFlamesBossMap",
    };

    /// <summary>The Twisted and The Elderslayers list stand-in areas nobody stands in (<c>MavenElderGuardian1..4</c>,
    /// <c>MavenAtlasExile1..4</c>, area level 0), each holding one boss. The areas where that boss is really fought
    /// (the Elder guardian maps, the Conqueror arenas of level 68 and 83) witness for the stand-in: their last boss is
    /// the stand-in's boss, or that boss without its <c>Uber</c> suffix. <paramref name="standIns"/> gives the stand-in
    /// by boss, for a Conqueror fought in the citadel of an ordinary map.</summary>
    static Dictionary<ushort, ushort> StandInWitnessAreas(HashSet<ushort> witnessHashes,
        Dictionary<ushort, (string AreaId, string Name, IReadOnlyList<string> FinalBosses)> areas,
        Dictionary<ushort, int> areaLevels, out Dictionary<string, ushort> standIns)
    {
        standIns = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (ushort hash in witnessHashes)
        {
            if (areaLevels.GetValueOrDefault(hash) != 0 || !areas.TryGetValue(hash, out var standIn)
                || standIn.FinalBosses.Count == 0) continue;
            string boss = standIn.FinalBosses[^1];
            standIns.TryAdd(boss, hash);
            if (boss.EndsWith("Uber", StringComparison.Ordinal))
                standIns.TryAdd(boss[..^"Uber".Length], hash);
        }
        var byArea = new Dictionary<ushort, ushort>();
        if (standIns.Count == 0) return byArea;
        foreach (var (hash, area) in areas)
        {
            if (areaLevels.GetValueOrDefault(hash) == 0 || witnessHashes.Contains(hash) || area.FinalBosses.Count == 0)
                continue;
            if (standIns.TryGetValue(area.FinalBosses[^1], out ushort key))
                byArea[hash] = key;
        }
        return byArea;
    }

    /// <summary>The arena copy the Maven stands in her Crucible: the boss's own <c>...Standalone</c> row, spelled with
    /// any case and underscores (<c>TheElderStandalone_</c>, <c>FragmentOfAngerSTANDALONE</c>); for a Conqueror's
    /// <c>...ApparitionUber</c> the <c>...ApparitionStandalone</c> row. A boss with no such row, or one the server
    /// cannot build yet, stays itself, or its <see cref="LaterFormOf"/> form. A first form stands as its last form:
    /// the client keeps a dead first form standing, waiting for the second (<c>Kitava1Map</c>, live 2026-12-31). The
    /// last form is the one
    /// <see cref="LaterFormOf"/> names, else, for a type <see cref="BossMods.TypeDropsNothing"/> calls a first form,
    /// the only <c>...Standalone</c> row the server can build under the boss's name (<c>Kitava2MapStandalone</c>).</summary>
    static string ArenaCopyOf(string bossId)
    {
        string boss = LaterFormOf.GetValueOrDefault(bossId, bossId);
        if (OwnArenaCopy(boss) is { } copy) return copy;
        if (global::Game.Monsters.Find(boss) is { } variety && variety.Id == boss
            && BossMods.TypeDropsNothing(variety.BaseType)
            && _arenaIdsByName.TryGetValue(variety.Name, out var named)
            && named.Where(id => global::Game.Monsters.Find(id) is { Supported: true } found && found.Id == id).ToList()
                is [string lastForm])
            return lastForm;
        return boss;
    }

    static string? OwnArenaCopy(string bossId)
    {
        string key = ArenaKey(bossId);
        if (key.EndsWith("uber", StringComparison.Ordinal)) key = key[..^"uber".Length];
        return _arenaIdByKey.TryGetValue(key + "standalone", out string? copy)
            && global::Game.Monsters.Find(copy) is { Supported: true } ? copy : null;
    }

    /// <summary>A first form whose map lists only it while its last form has another name: the Basilica's Konley, the
    /// Unrepentant becomes The Cleansing Light.</summary>
    static readonly Dictionary<string, string> LaterFormOf = new(StringComparer.Ordinal)
    {
        ["Metadata/Monsters/AvariusCasticus/AvariusCasticusMap"] = "Metadata/Monsters/AvariusCasticus/AvariusCasticusDivineMap",
    };

    // The Feared stands the Synthete Nightmare's arena copy (LifeMultiplier 2430) for Venarius, not his own
    // ...Standalone row (400): kept from main (aa4e8a7167).
    const string VenariusBoss = "Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss";
    const string FearedVenariusCopy = "Metadata/Monsters/LeagueSynthesis/SynthesisSoulstealerBoss2Standalone";

    static string ArenaKey(string varietyId) => varietyId.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();

    public static bool IsVoidWitnessArea(ushort areaHash16) =>
        _voidWitnessAreaHashes.Contains(areaHash16) || _standInWitnessByArea.ContainsKey(areaHash16);

    /// <summary>The witness an area saves: the stand-in of an Elder guardian map or Conqueror arena, else itself.
    /// </summary>
    static ushort WitnessKeyOf(ushort areaHash16) =>
        _standInWitnessByArea.GetValueOrDefault(areaHash16, areaHash16);

    /// <summary>Whether this is the Conqueror of the map's citadel, whom she waits for after the map's boss.</summary>
    internal static bool WatchesConqueror(Player player, string varietyId)
    {
        if (player.Instance is not { } instance || !MapStates.TryGetValue(instance, out var state)) return false;
        lock (state)
            return state.Active && !state.Completed && IsConqueror(state, varietyId);
    }

    static bool IsConqueror(MapWitnessState state, string varietyId) =>
        state.ConquerorWitness != 0 && _standInWitnessByBoss.GetValueOrDefault(varietyId) == state.ConquerorWitness;

    // ---- Witness persistence ----------------------------------------------------------------------------------------

    public static HashSet<ushort> WitnessedAreas(ISavedData data) => [.. ParseHashes(data.Get(WitnessedDataKey))];

    /// <summary>The witnessed areas in the order the Maven witnessed them.</summary>
    static List<ushort> WitnessOrder(ISavedData data) => ParseHashes(data.Get(WitnessedDataKey));

    public static IReadOnlyList<ushort> WitnessedAreaHashes(ISavedData data) =>
        [.. WitnessedAreas(data).Order()];

    public static bool AddWitnessedArea(ISavedData data, ushort areaHash16)
    {
        if (areaHash16 == 0) return false;
        return data.Change(WitnessedDataKey, old =>
        {
            var list = ParseHashes(old);
            if (list.Contains(areaHash16)) return null;
            list.Add(areaHash16);
            return FormatHashes(list);
        });
    }

    public static bool RemoveWitnessedAreas(ISavedData data, IEnumerable<ushort> areaHashes)
    {
        var toRemove = areaHashes.ToHashSet();
        if (toRemove.Count == 0) return false;
        return data.Change(WitnessedDataKey, old =>
        {
            var list = ParseHashes(old);
            return list.RemoveAll(toRemove.Contains) == 0 ? null : FormatHashes(list);
        });
    }

    public static bool ClearWitnessedAreas(ISavedData data) =>
        data.Change(WitnessedDataKey, old => string.IsNullOrEmpty(old) ? null : "");

    static List<ushort> ParseHashes(string? raw)
    {
        var list = new List<ushort>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (ushort.TryParse(part, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out ushort h) && h != 0 && !list.Contains(h))
                list.Add(h);
        return list;
    }

    static string FormatHashes(List<ushort> list) =>
        string.Join(',', list.Select(h => h.ToString("x4", System.Globalization.CultureInfo.InvariantCulture)));

    // ---- MavenFights progression helpers -----------------------------------------------------------------------------

    /// <summary>Returns the currently active <c>Atlas1..5</c> Maven fight based on completion LQFs 979..982.</summary>
    public static MapBossFights.Invitation? ActiveAtlasFight(IReadOnlySet<int> leagueFlags)
    {
        var fights = MapBossFights.Current;
        if (fights is null) return null;
        MapBossFights.Invitation? last = null;
        foreach (var inv in fights.Invitations)
        {
            if (inv.IsVoid) continue;
            last = inv;
            if (inv.CompleteLeagueFlag > 0 && !leagueFlags.Contains(inv.CompleteLeagueFlag))
                return inv;
        }
        return last;
    }

    /// <summary>Counts distinct witnessed normal Atlas maps (<c>AtlasNode.__col28 == 1</c>) currently stored.</summary>
    public static int CountWitnessedAtlasMaps(IReadOnlySet<ushort> witnessedAreas)
    {
        int count = 0;
        foreach (ushort hash in witnessedAreas)
            if (AtlasProgress.FindByAreaHash16(hash) is { IsWitnessable: true })
                count++;
        return count;
    }

    /// <summary>Resolves the player's current Maven dialogue escalation tier (0..5 = T1..T6).</summary>
    public static int CurrentMavenTierIndex(IReadOnlySet<int> leagueFlags)
    {
        int completed = 0;
        for (int lqf = 979; lqf <= 983; lqf++)
            if (leagueFlags.Contains(lqf)) completed++;
        return Math.Clamp(completed, 0, 5);
    }

    /// <summary>Plays a <c>MavenDialog</c> row's <c>NPCTextAudio</c> line at the player's current Maven tier.</summary>
    public static async Task<bool> PlayMavenDialog(Player player, string dialogId, uint speakerObjectId = 0)
    {
        if (!_mavenDialogs.TryGetValue(dialogId, out var tiers)) return false;
        int tier = CurrentMavenTierIndex(player.Character.LeagueQuestFlags);
        int? audioRow = null;
        for (int t = Math.Min(tier, tiers.Length - 1); t >= 0; t--)
            if (tiers[t] is int found and >= 0) { audioRow = found; break; }
        if (audioRow is null)
            audioRow = tiers.FirstOrDefault(r => r is >= 0);
        if (audioRow is not int row) return false;
        int speakerRow = global::Game.Npcs.Find(MavenSpeakerNpcId)?.Row ?? 493;
        await Send(player, InstanceNpcs.TextAudio(speakerObjectId, (ushort)speakerRow, (ushort)row),
            $"0x01c7 MavenDialog {dialogId} (T{tier + 1} → NPCTextAudio {row})");
        return true;
    }

    // ---- Ruleset 112 (MavenBossFightRules) wire packets --------------------------------------------------------------

    /// <summary>S→C 0x001e ruleset string event (<c>0x1421a44a0</c>): <c>u16 0x001e, u32 BE entityId, u16 BE len, ASCII</c>.</summary>
    public static byte[] RulesetEventPacket(uint entityId, string eventName)
    {
        byte[] ascii = Encoding.ASCII.GetBytes(eventName);
        return new LoginWriter()
            .U16(RulesetEventId)
            .U32(entityId)
            .U16(checked((ushort)ascii.Length))
            .Bytes(ascii)
            .ToArray();
    }

    // FUN_141731a60 / 1417318d0: the last four floats are coefficients and time, in radians and seconds.
    public static byte[] MavenBossRingStatePacket(byte state, float angle, float speed, float acceleration, float elapsedSeconds)
    {
        var payload = new BlobWriter().U8(0).U8(state).F32(angle).F32(speed).F32(acceleration).F32(elapsedSeconds).ToArray();
        return InstanceRulesets.Data(MavenBossRulesetRow, payload);
    }

    /// <summary>S→C 0x02c9 Ruleset 112 sub-id 1: stop rings.</summary>
    public static byte[] MavenBossStopRingsPacket() =>
        InstanceRulesets.Data(MavenBossRulesetRow, [1]);

    /// <summary>S→C 0x02c9 Ruleset 112 sub-id 2: start rings.</summary>
    public static byte[] MavenBossStartRingsPacket() =>
        InstanceRulesets.Data(MavenBossRulesetRow, [2]);

    // ---- Transient AreaQuestFlags ------------------------------------------------------------------------------------

    /// <summary>Zero-allocation transient quest flags for <c>MavenHub</c> and <c>MavenBoss</c>.</summary>
    internal static IReadOnlyList<string> TransientAreaFlags(Player player)
    {
        if (player.Layout.Id == MavenBossAreaId)
            return FlagsMavenBossArea;
        if (player.Layout.Id == MavenHubAreaId)
        {
            var run = global::Game.MapRunOf(player);
            bool owner = run is null || Saves.SaveNames.Equals(run.Owner, CharacterName(player));
            // A state whose first entry has not decided the fight yet counts as none.
            bool isVoid = CrucibleStates.TryGetValue(player.Instance, out var st) && st.Initialized
                ? st.Fight?.IsVoid == true
                : (run is { ItemRow: > 0 } && MapBossFights.Current.InvitationOf(run.ItemRow)?.IsVoid == true);
            bool started = st?.Started == true;
            bool complete = st?.Completed == true;
            if (isVoid)
            {
                if (complete) return owner ? FlagsHubVoidCompleteOwner : FlagsHubVoidComplete;
                if (started) return owner ? FlagsHubVoidStartedOwner : FlagsHubVoidStarted;
                return owner ? FlagsHubVoidReadyOwner : FlagsHubVoidReady;
            }
            if (complete) return owner ? FlagsHubAtlasCompleteOwner : FlagsHubAtlasComplete;
            if (started) return owner ? FlagsHubAtlasStartedOwner : FlagsHubAtlasStarted;
            return owner ? FlagsHubAtlasReadyOwner : FlagsHubAtlasReady;
        }
        if (MapDevice.OpenOf(CharacterName(player)) is { PortalsLeft: > 0, Area.Id: MavenHubAreaId } open)
        {
            bool isVoid = open.ItemRow > 0 && MapBossFights.Current.InvitationOf(open.ItemRow)?.IsVoid == true;
            return isVoid ? FlagsVoidPortalsOpen : FlagsAtlasPortalsOpen;
        }
        return FlagsNone;
    }

    // ---- Kirac open_maven_invitation → 0x7b 0x52 + MavenInvitations slot 0..10 ---------------------------------------

    const string InvitationWindow = "maven-invitation";

    internal static void RegisterInvitationSlots(string owner)
    {
        const byte row = PlayerInventories.MavenInvitations;
        // Kirac supplies the whole row. Allow crafting in the invitation window, but never a pickup or swap.
        GameEvents.InventoryPick.Add(owner, (_, pick) =>
            Task.FromResult(PlayerInventories.Row(pick.InventoryId) == row));
        GameEvents.InventoryPlacementRefusal.Add(owner, placement => placement.Row == row
            ? "Kirac supplies the invitation" : null);
        GameEvents.RowHoldsItems.Add(owner, (player, source) => source == row
            && (player.ModuleWindow != InvitationWindow || player.Trade is not null || player.Sale is not null));
    }

    /// <summary>Handles Kirac's <c>DispatchRulesetEvent("open_maven_invitation &lt;FightId&gt;")</c>:
    /// ensures the invitation item sits in <c>PlayerInventories.MavenInvitations</c> slot <c>0..10</c> and opens the
    /// native Maven Invitation Map Device screen (<c>S→C 0x007b</c> kind <c>0x52</c>, <c>u8 invSlot</c>) so Activate
    /// sends <c>C→S 0x0298</c>.</summary>
    public static async Task<bool> OpenMavenInvitationUi(Player player, string script)
    {
        var match = OpenMavenInvitationRegex.Match(script ?? "");
        if (!match.Success) return false;
        string fightId = match.Groups[1].Value;
        var fight = MapBossFights.Current?.InvitationById(fightId);
        if (fight is null || ItemsFor(player).Row(fight.ItemRow) is not { } type)
            return false;
        if (!InvitationOpenable(fight, player.Character.LeagueQuestFlags))
        {
            Console.WriteLine($"[maven] {player.Connection.Remote} open_maven_invitation {fight.Id}: "
                + "refused, not ready or not the current step");
            return true;
        }

        byte slot = (byte)Math.Clamp(fight.Slot, 0, 10);
        var items = ItemsOf(player);
        var (talkingTo, window) = (player.TalkingTo, player.ModuleWindow);
        const byte row = PlayerInventories.MavenInvitations;
        var created = Saves.Atomically(() => items.Items(row).Any(i => i.X == slot)
            ? null : items.Add(row, slot, 0, ItemCatalog.Create(type)));
        if (created is not null)
        {
            await Send(player, InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(row),
                items.NextRevision(row), [], [created]),
                $"0x00bf MavenInvitations slot {slot}: placed {type.Name} ({fight.Id})");
        }
        if (player.Closed || player.LeavingArea || player.TalkingTo != talkingTo || player.ModuleWindow != window)
            return true;
        player.ModuleWindow = InvitationWindow;
        player.ModuleWindowAnchor = null;
        await Send(player, InstanceWaypoints.OpenUi(MavenInvitationUiKind, slot),
            $"0x007b open MavenInvitationMapDeviceScreen (kind 0x52, slot {slot} {fight.Id})");
        return true;
    }

    // ---- RulesetEvent hook (set_maven_region_flag, maven_dialog:*, open_maven_invitation) -----------------------------

    internal static async Task<bool> OnRulesetEvent(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk, string ev)
    {
        if (ev.StartsWith("open_maven_invitation", StringComparison.OrdinalIgnoreCase))
            return await OpenMavenInvitationUi(player, ev);

        if (string.Equals(ev, "set_maven_region_flag", StringComparison.OrdinalIgnoreCase))
        {
            await ActivateFirstWitnessInCurrentMap(player);
            return true;
        }

        if (ev.StartsWith("maven_dialog:", StringComparison.OrdinalIgnoreCase))
        {
            string dialogId = ev["maven_dialog:".Length..].Trim();
            return await PlayMavenDialog(player, dialogId, npcId);
        }

        return false;
    }

    static async Task ActivateFirstWitnessInCurrentMap(Player player)
    {
        var state = MapStates.GetOrCreateValue(player.Instance);
        bool first = !player.Character.LeagueQuestFlags.Contains(EnvoyEncounters.LqfMavenBeacon)
            && !ClientHasQuestFlag(player, "HaveMavenMapDeviceAlteration");
        lock (state)
        {
            state.FirstWitness = first;
            state.WitnessesMap |= first;
        }
        await EnsureMavenSpectatorSpawned(player, state);
        await PlayMavenDialog(player, "MavenBossFightEncounter", state.SpectatorId);
    }

    // ---- AreaRuleset, PlayerEntered, AreaTick, ObjectUse, Kill, MessagesHandled --------------------------------------

    internal static (byte Row, byte? PreloadGroup)? AreaRulesetFor(Player player) =>
        player.Layout.Id == MavenBossAreaId ? (MavenBossRulesetRow, null) : null;

    internal static async Task OnPlayerEntered(Player player)
    {
        await SyncWritAccess(player);
        if (player.Layout.Id == MavenHubAreaId)
        {
            await EnterMavenHub(player);
            return;
        }
        if (player.Layout.Id == MavenBossAreaId)
        {
            await EnterMavenBoss(player);
            return;
        }
        await CheckEnterWitnessedMap(player);
    }

    public static async Task CheckEnterWitnessedMap(Player player)
    {
        var run = global::Game.MapRunOf(player);
        if (run is null) return;
        var lqfs = player.Character.LeagueQuestFlags;
        bool firstWitness = run.Atlas && run.Area.Tier >= 3 && run.Mods.MapRarity != ItemRarity.Unique
            && lqfs.Contains(EnvoyEncounters.LqfEnvoyMavenWarning)
            && !lqfs.Contains(EnvoyEncounters.LqfMavenBeacon)
            && !ClientHasQuestFlag(player, "HaveMavenMapDeviceAlteration");

        bool regularWitness = false;
        ushort conquerorWitness = 0;
        if (run.BossOption == 1 && lqfs.Contains(EnvoyEncounters.LqfMavenBeacon))
        {
            var data = WorldOf(PlayerOf(player)).AccountData;
            var witnessed = WitnessedAreas(data);
            if (!witnessed.Contains(WitnessKeyOf(player.Layout.Hash)))
            {
                if (IsVoidWitnessArea(player.Layout.Hash))
                    regularWitness = true;
                else if (AtlasProgress.OfArea(player.Layout.Id) is { IsWitnessable: true })
                {
                    var activeFight = ActiveAtlasFight(lqfs);
                    if (activeFight is null || run.Area.Tier >= activeFight.MinMapTier)
                        regularWitness = true;
                }
            }
            // A Conqueror of any level counts, whatever his map's tier and witness.
            if (HunterCitadel.BossOf(player) is { } conqueror
                && _standInWitnessByBoss.TryGetValue(conqueror, out ushort standIn) && !witnessed.Contains(standIn))
                conquerorWitness = standIn;
        }

        bool witnessesMap = firstWitness || regularWitness;
        if (!witnessesMap && conquerorWitness == 0) return;
        var state = MapStates.GetOrCreateValue(player.Instance);
        lock (state)
        {
            state.FirstWitness |= firstWitness;
            state.WitnessesMap |= witnessesMap;
            if (conquerorWitness != 0 && state.ConquerorWitness == 0)
            {
                state.ConquerorWitness = conquerorWitness;
                state.Completed = false;
            }
        }
        await EnsureMavenSpectatorSpawned(player, state);
        ushort here = player.Layout.Hash;
        string? comment = witnessesMap ? BossComment(here) : null;
        string encounter = witnessesMap && !IsVoidWitnessArea(here) ? comment ?? "MavenBossFightEncounter"
            : FirstOffAtlasWitness(player, WorldOf(PlayerOf(player)).AccountData) ? "MavenFirstOffAtlassBossEncounter"
            : comment ?? "MavenOffAtlasBossEncounter";
        await PlayMavenDialog(player, encounter, state.SpectatorId);
    }

    /// <summary>Her comment on the map's boss in place of the plain encounter line. Estimated (only the line names say
    /// where they belong): Sirus, The Elder, The Shaper and Kitava by their varieties, "Three." for three different
    /// bosses, "Many!" for any other number above one; none for anything else. Her Merveil comment has no moment: no
    /// area with Merveil can be witnessed.</summary>
    static string? BossComment(ushort areaHash)
    {
        if (!_worldAreasByHash.TryGetValue(areaHash, out var info)) return null;
        var bosses = info.FinalBosses;
        static bool Is(string id, string prefix) => id.Split('/')[^1].StartsWith(prefix, StringComparison.Ordinal);
        if (bosses.Any(b => Is(b, "AtlasExile5"))) return "MavenSirusComment";
        if (bosses.Any(b => Is(b, "TheElder"))) return "MavenElderComment";
        if (bosses.Any(b => Is(b, "TheShaper"))) return "MavenShaperComment";
        if (bosses.Any(b => Is(b, "KitavaFinalMap"))) return "MavenKitavaComment";
        return bosses.Count == 3 ? "MavenTrioFightComment" : bosses.Count > 1 ? "MavenGroupBossFightComment" : null;
    }

    /// <summary>Whether this would be the first boss she witnesses off the Atlas. Estimated: no off-Atlas witness is
    /// saved and no off-Atlas invitation (Void1..6) was ever won, so it can be the first again after a lost
    /// invitation.</summary>
    static bool FirstOffAtlasWitness(Player player, ISavedData data)
    {
        var lqfs = player.Character.LeagueQuestFlags;
        return !WitnessedAreas(data).Any(IsVoidWitnessArea)
            && MapBossFights.Current?.Invitations.Any(f => f.IsVoid && lqfs.Contains(f.CompleteLeagueFlag)) != true;
    }

    static async Task EnsureMavenSpectatorSpawned(Player player, MapWitnessState state)
    {
        if (SpawnedSpectators.TryGetValue(player, out var shown)
            && ReferenceEquals(shown.Area, player.Area) && shown.Epoch == player.ProjectileEpoch)
        {
            if (state.SpectatorId == 0) state.SpectatorId = shown.SpectatorId;
            return;
        }
        uint existingId = 0;
        lock (player.Npcs)
        {
            foreach (var (id, npc) in player.Npcs)
                if (string.Equals(npc.Npc.Id, MavenObserverNpcId, StringComparison.Ordinal)) { existingId = id; break; }
        }
        if (existingId != 0)
        {
            state.SpectatorId = existingId;
            state.SpectatorSpawned = true;
            SpawnedSpectators.AddOrUpdate(player, new SpawnedSpectator(player.Area, player.ProjectileEpoch, existingId));
            return;
        }
        if (global::Game.Npcs.Find(MavenObserverNpcId) is not { Supported: true } observer) return;
        var boss = player.Area.Monsters.Values.FirstOrDefault(m => !m.Dead && m.Rarity == MonsterRarity.Unique);
        var at = boss is not null
            ? player.Layout.Near((boss.Walk.Position(global::Game.AreaTime(player)).X + 6,
                boss.Walk.Position(global::Game.AreaTime(player)).Y - 6))
            : player.Layout.Near((player.Layout.SpawnX + 8, player.Layout.SpawnY));
        uint spawnedId = await global::Game.SpawnNpc(player, observer, at.X, at.Y, 0f);
        if (spawnedId == 0) return;
        lock (state)
        {
            state.SpectatorId = spawnedId;
            state.SpectatorSpawned = true;
        }
        SpawnedSpectators.AddOrUpdate(player, new SpawnedSpectator(player.Area, player.ProjectileEpoch, spawnedId));
    }

    /// <summary>Scales Destructive Play's 1–3 summoned bosses inversely with remaining monsters in the map.</summary>
    public static int DestructivePlayBossCount(int remainingMonsters) =>
        remainingMonsters < 50 ? 3 : remainingMonsters < 120 ? 2 : 1;

    /// <summary>AreaTick binding: in the Maven's Crucible, breaks bosses out of their stasis pods (3 out, the next by a
    /// kill or every 7 seconds) and counts the living; in a watched map, helps the boss and speaks when it changes
    /// phase.</summary>
    public static Func<Player, double, Task>? TickBinding(Player player)
    {
        if (player.Layout.Id == MavenHubAreaId)
        {
            return async (p, _) =>
            {
                if (p.Closed || p.LeavingArea || _unloaded) return;
                if (!CrucibleStates.TryGetValue(p.Instance, out var state) || !state.Initialized || !state.DeviceCreated)
                {
                    // The module was reloaded under a player standing in an arena whose fight had ended: no entry
                    // comes to set it up again, so the tick does, and each second again until one set-up went
                    // through (the player it ran for may have left on the way, with others still standing there).
                    // Likewise an arena whose centre object's create reached nobody, after a reload or on an entry:
                    // the tick makes it again. Never waiting for the gate: an entry may hold it.
                    if (state is not { Initialized: true } && !p.Instance.ContentState.ContainsKey(SavedCrucibleKey)) return;
                    state ??= CrucibleStates.GetValue(p.Instance, static instance => new CrucibleState(instance));
                    double at = global::Game.AreaTime(p);
                    if (at >= Volatile.Read(ref state.SetUpRetryAt))
                    {
                        Volatile.Write(ref state.SetUpRetryAt, at + CrucibleRetrySeconds);
                        try { await SetUpCrucible(p, state, skipIfBusy: true); }
                        catch (Exception ex) { Console.WriteLine($"[maven] Crucible set-up from the hub tick failed: {ex}"); }
                    }
                    if (!state.Initialized) return;
                }
                if (!state.Started) return;
                await CrucibleTick(p, state, global::Game.AreaTime(p));
            };
        }
        if (player.Layout.Id == MavenBossAreaId) return null;
        if (global::Game.MapRunOf(player) is null) return null;
        return async (p, _) =>
        {
            if (p.Closed || p.LeavingArea) return;
            // One read: the map state and every help record below name this same instance.
            var instance = p.Instance;
            if (instance is null || !MapStates.TryGetValue(instance, out var state)) return;
            // Before the early return: a help still running when the map's boss dies must still end.
            await ExpireHelpEffects(p, instance, state, AreaTime(p));
            if (!state.Active || state.Completed) return;
            await EnsureMavenSpectatorSpawned(p, state);
            uint cachedBossId;
            int cachedSearchVer;
            lock (state)
            {
                cachedBossId = state.BossId;
                cachedSearchVer = state.BossSearchVersion;
            }

            uint targetKey = 0;
            SpawnedMonster? boss = null;
            AtlasProgress.Node? node = null;
            using (global::Game.ProjectileMutation(p, advance: false))
            {
                if (cachedBossId != 0 && p.Area.Monsters.TryGetValue(cachedBossId, out var cachedBoss)
                    && !cachedBoss.Dead && cachedBoss.Life > 0 && cachedBoss.Rarity == MonsterRarity.Unique)
                {
                    targetKey = cachedBossId;
                    boss = cachedBoss;
                }
                else
                {
                    int ver = p.Area.MonstersVersion;
                    if (cachedBossId == 0 && cachedSearchVer == ver) return;
                    node = AtlasProgress.OfArea(p.Layout.Id);
                    var living = p.Area.SyncLivingMonsters();
                    for (int i = 0; i < living.Count; i++)
                    {
                        var (id, m) = living[i];
                        if (m.Dead || m.Life == 0 || m.Rarity != MonsterRarity.Unique) continue;
                        if (m.Variety is { } v && !IsWatchedBoss(p, state, node, v.Id)) continue;
                        targetKey = id;
                        boss = m;
                        break;
                    }
                    lock (state)
                    {
                        state.BossId = targetKey;
                        state.BossSearchVersion = ver;
                    }
                }
            }
            if (boss is null || boss.MaxLife == 0) return;

            int phase = boss.LifePhases is { } gate ? gate.Completed + (gate.Active ? 1 : 0) : 0;
            bool newPhase;
            lock (state)
            {
                newPhase = targetKey == cachedBossId && phase > state.BossPhase;
                state.BossPhase = phase;
            }
            if (newPhase)
                foreach (var peer in InstancePeers(p))
                    await PlayMavenDialog(peer, "MavenWitnessPhaseTransition", state.SpectatorId);

            if (!state.ExtraBossesSpawned && boss.Life < boss.MaxLife)
            {
                node ??= AtlasProgress.OfArea(p.Layout.Id);
                state.ExtraBossesSpawned = true;
                int extraChance = global::Game.MapModsOf(p)?.Get(Stat.AtlasKeystoneMavenSpawnsExtraMapBossesWhileWitnessingChancePct) ?? 0;
                if (Quantities.HasOverrides)
                    extraChance = (int)Math.Clamp(Quantities.Of("wave13_percent_chance_clamped",
                        Math.Clamp(extraChance, 0, 100), PercentChanceClampedInputs, [extraChance], LeagueFor(p)), 0, 100);
                if (extraChance > 0 && (extraChance >= 100 || global::Game.AreaRng(p).Next(100) < extraChance))
                {
                    var rng = global::Game.AreaRng(p);
                    var supported = MapScarabBosses.Bosses.Where(v => v.Supported).ToArray();
                    var pool = node is { FinalBosses.Count: > 0 }
                        ? supported.Where(v => !node.FinalBosses.Contains(v.Id)).ToArray()
                        : supported;
                    if (pool.Length == 0) pool = supported;
                    if (pool.Length > 0)
                    {
                        int count = DestructivePlayBossCount(global::Game.LivingMonstersLocked(p));
                        var origin = boss.Walk.Position(AreaTime(p));
                        byte lvl = (byte)Math.Clamp(global::Game.MapRunOf(p)?.Area.Level ?? 75, 1, 100);
                        for (int i = 0; i < count; i++)
                        {
                            var chosen = pool[rng.Next(pool.Length)];
                            double angle = 2.0 * Math.PI * i / count;
                            var pos = p.Layout.Near((origin.X + (int)Math.Round(Math.Cos(angle) * 16), origin.Y + (int)Math.Round(Math.Sin(angle) * 16)));
                            uint extraId = await global::Game.SpawnMonster(p, chosen, lvl, MonsterRarity.Unique, pos.X, pos.Y, log: true, alone: false, unrisen: false, bulk: true,
                                owned: (id, _) => AtlasKeystoneMechanics.MarkDestructivePlayBoss(instance, id));
                            if (extraId != 0) AtlasKeystoneMechanics.MarkDestructivePlayBoss(instance, extraId);
                        }
                        await PlayMavenDialog(p, "MavenReleaseBossIntoArena", state.SpectatorId);
                    }
                }
            }

            if (boss.Life < boss.MaxLife) await HelpWatchedBoss(p, instance, state, targetKey, boss);
        };
    }

    /// <summary>Whether a unique is a boss she watches: the citadel's Conqueror, or a final boss of the map or area
    /// (only a listed boss's death is witnessed).</summary>
    static bool IsWatchedBoss(Player player, MapWitnessState state, AtlasProgress.Node? node, string varietyId)
    {
        if (IsConqueror(state, varietyId)) return true;
        if (!state.WitnessesMap) return false;
        if (node is not null) return node.FinalBosses.Contains(varietyId);
        return _worldAreasByHash.TryGetValue(player.Layout.Hash, out var area) && area.FinalBosses.Contains(varietyId);
    }

    // ---- Her help to the boss she watches -------------------------------------------------------------------------

    // The help skills of TheMavenMap (MonsterVarieties 9026) the server can carry out; the guard's cooldown is from
    // GrantedEffectsPerLevel (GrantedEffects 10617 MavenMapQuickGuardAlly, Cooldown 10000). The tendrils, the decay on
    // hit, the clone and the four orb skills need monsters, ground effects or on-hit damage the server does not build
    // yet; they are left out.
    // Estimated (no source, the user's call 2026-12-26): she casts one random help skill that is ready, one at a time,
    // once the boss has lost life; her cast time is 2.5 s (GrantedEffects), so she picks again 2.5 s after a cast.
    const double MavenHelpCastSeconds = 2.5, MavenGuardCooldown = 10.0, MavenGuardSeconds = 3.0, MavenHealSeconds = 2.0;
    // Estimated: the heal is about 20% of the boss's life over 2 s (the user, 2026-12-26): 600% per minute, given to
    // its energy shield too, which buff 1772 maven_boss_heal also regenerates. The client lists no cooldown; poewiki
    // says it grows after every cast, so 10 s after the first heal and 5 s more per heal on the same boss (Estimated,
    // no number anywhere).
    const int MavenHealRegenPerMinutePct = 600;
    const double MavenHealFirstCooldown = 10.0, MavenHealCooldownStep = 5.0;
    // Estimated: the guard's buff 1789 maven_quick_guard holds additional physical damage reduction and all
    // resistances; the client's "absorbs 75% of damage for 3 s" is given as 75 to both, without the absorb cap.
    const int MavenGuardReductionPct = 75;
    const string MavenHealStats = "maven_boss_heal", MavenGuardStats = "maven_quick_guard";
    static readonly Dictionary<uint, int> MavenHealBuffStats = new()
    {
        [Stat.LifeRegenerationRatePerMinutePct] = MavenHealRegenPerMinutePct,
        [Stat.BaseEnergyShieldRegenerationRatePerMinutePct] = MavenHealRegenPerMinutePct,
    };
    static readonly Dictionary<uint, int> MavenGuardBuffStats = new()
    {
        [Stat.BaseAdditionalPhysicalDamageReductionPct] = MavenGuardReductionPct,
        [Stat.ResistAllPct] = MavenGuardReductionPct,
    };

    static async Task HelpWatchedBoss(Player p, InstanceState instance, MapWitnessState state, uint targetKey,
        SpawnedMonster boss)
    {
        double now = AreaTime(p);
        string skill;
        double prevNextHelpAt, prevSkillReadyAt;
        bool hadPrevSkillReady;
        uint prevHealTarget;
        int prevHealCasts;
        long myGen;
        lock (state)
        {
            if (now < state.NextHelpAt) return;
            prevNextHelpAt = state.NextHelpAt;
            prevHealTarget = state.HealTarget;
            prevHealCasts = state.HealCasts;
            if (state.HealTarget != targetKey)
            {
                state.HealTarget = targetKey;
                state.HealCasts = 0;
            }
            bool healReady = now >= state.HelpReadyAt.GetValueOrDefault(MavenHealStats, double.NegativeInfinity);
            bool guardReady = now >= state.HelpReadyAt.GetValueOrDefault(MavenGuardStats, double.NegativeInfinity);
            if (!healReady && !guardReady) return;
            skill = healReady && guardReady ? (global::Game.AreaRng(p).Next(2) == 0 ? MavenHealStats : MavenGuardStats)
                : healReady ? MavenHealStats : MavenGuardStats;
            hadPrevSkillReady = state.HelpReadyAt.TryGetValue(skill, out prevSkillReadyAt);
            state.NextHelpAt = now + MavenHelpCastSeconds;
            state.HelpReadyAt[skill] = now + (skill == MavenHealStats
                ? MavenHealFirstCooldown + MavenHealCooldownStep * state.HealCasts++
                : MavenGuardCooldown);
            myGen = ++state.HelpGeneration;
        }
        bool heal = skill == MavenHealStats;
        double seconds = heal ? MavenHealSeconds : MavenGuardSeconds;
        var effect = new HelpEffect(now + seconds, targetKey, boss, p.NextBuff++, skill);
        // Listed and set under one lock, so an unload (ClearTables) sees every stat to take off, and none comes after.
        lock (state)
        {
            if (_unloaded) return;
            state.HelpEffects.Add(effect);
            boss.SetTemporaryStats(skill, heal ? MavenHealBuffStats : MavenGuardBuffStats);
        }
        // The buff is the area's record, so if this player left meanwhile, or a send fails, another one in the map
        // carries it. Buff.Add fills the fields the row's client behaviour reads: maven_quick_guard (QuickGuardBuff)
        // reads one list word, its remaining absorb, and the client crashes without it.
        byte[] buff = new Buff(heal ? MavenBossHealBuffRow : MavenQuickGuardBuffRow, state.SpectatorId,
            U68: Buff.Seconds(seconds)).Add(targetKey, effect.BuffInstance);
        // Checked at each carrier's send gate: once the effect ended (expiry, unload) before its buff went out, no
        // carrier sends it, so no 0x01c1 can follow its end with nothing left to take it off.
        var carrier = await SendHelpRecord(p, instance, null, targetKey, () =>
        {
            lock (state)
            {
                if (!state.HelpEffects.Contains(effect)) return null;
                effect.Shown = true;
                return buff;
            }
        }, $"0x01c1 Maven {(heal ? "heal" : "guard")} on boss 0x{targetKey:x} for {seconds} s");
        if (carrier is null)
        {
            // Nobody in the map received the buff: clear any phantom Shown flag, take off her stats, and restore
            // cooldown/cast advancement only if this cast still owns the effect and no newer cast took over.
            lock (state)
            {
                effect.Shown = false;
                if (state.HelpEffects.Remove(effect))
                {
                    boss.RemoveTemporaryStats(skill);
                    if (state.HelpGeneration == myGen)
                    {
                        state.NextHelpAt = prevNextHelpAt;
                        state.HealTarget = prevHealTarget;
                        state.HealCasts = prevHealCasts;
                        if (hadPrevSkillReady) state.HelpReadyAt[skill] = prevSkillReadyAt;
                        else state.HelpReadyAt.Remove(skill);
                    }
                }
            }
            return;
        }
        Console.WriteLine($"[maven] {p.Character.Name}: Maven casts {(heal ? "her heal" : "her guard")} "
            + $"on boss 0x{targetKey:x} ({boss.Life}/{boss.MaxLife} life)");
        // After the send: her line only to a player still in this map, and not once the module unloaded.
        if (ReferenceEquals(carrier, p) && !_unloaded && !p.Closed && !p.LeavingArea
            && ReferenceEquals(p.Instance, instance))
            await PlayMavenDialog(p, heal ? "MavenHealSkill" : "MavenGuardSkill", state.SpectatorId);
    }

    static async Task ExpireHelpEffects(Player p, InstanceState instance, MapWitnessState state, double now)
    {
        List<HelpEffect>? due = null;
        lock (state)
        {
            for (int i = state.HelpEffects.Count - 1; i >= 0; i--)
                if (now >= state.HelpEffects[i].Until)
                {
                    (due ??= []).Add(state.HelpEffects[i]);
                    state.HelpEffects.RemoveAt(i);
                }
        }
        if (due is null) return;
        // Every stat comes off before any send, so a send that fails cannot leave one behind.
        foreach (var effect in due) effect.Monster.RemoveTemporaryStats(effect.StatsKey);
        // Shared over the removals, so a carrier whose send failed is not picked again for the next one.
        HashSet<Player>? failed = null;
        // Shown is final now: it is only set under the lock while the effect is listed. A buff never shown gets no
        // 0x01c2, and its own send finds the effect gone at the gate and is dropped.
        foreach (var effect in due)
        {
            if (!effect.Shown) continue;
            failed ??= [];
            byte[] removal = InstanceEntities.RemoveBuff(effect.Target, effect.BuffInstance);
            if (await SendHelpRecord(p, instance, failed, effect.Target, () => removal,
                    $"0x01c2 Maven help buff ended on 0x{effect.Target:x}") is null)
                return;
        }
    }

    /// <summary>Sends one of her help records (a buff or its removal: the area's record) to
    /// <paramref name="preferred"/> if still live in <paramref name="instance"/>, else to another live player there,
    /// moving on to the next one when a send throws or is not delivered (closed session, area left, gate refused).
    /// Every such player joins <paramref name="failed"/> and is skipped from then on, even while its socket still
    /// looks open. <paramref name="record"/> runs at the send gate; null there withdraws the record and stops. Returns
    /// the player that got it, or null when it was withdrawn or no player is left.</summary>
    static async Task<Player?> SendHelpRecord(Player preferred, InstanceState instance, HashSet<Player>? failed,
        uint target, Func<byte[]?> record, string log)
    {
        bool withdrawn = false;
        byte[]? AtGate() => record() is { } bytes ? bytes : Withdraw();
        byte[]? Withdraw()
        {
            withdrawn = true;
            return null;
        }
        while (HelpCarrier(preferred, instance, failed) is { } carrier)
        {
            bool sent;
            try { sent = await global::Game.SendWorldRecord(carrier, target, AtGate, log); }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                sent = false;
            }
            if (sent) return carrier;
            if (withdrawn) return null;
            (failed ??= []).Add(carrier);
        }
        return null;
    }

    static Player? HelpCarrier(Player preferred, InstanceState instance, HashSet<Player>? failed)
    {
        if (IsHelpCarrier(preferred, instance, failed)) return preferred;
        foreach (var peer in instance.PlayersExcept(0))
            if (IsHelpCarrier(peer, instance, failed)) return peer;
        return null;
    }

    static bool IsHelpCarrier(Player peer, InstanceState instance, HashSet<Player>? failed) =>
        failed?.Contains(peer) != true && !peer.Closed && !peer.LeavingArea
        && !peer.Connection.WorldOutput.Closed && ReferenceEquals(peer.Instance, instance);

    // ---- Map boss kill: first witness Beacon drop OR regular witness recording ---------------------------------------

    /// <summary>Processes Maven witnessing when a map's final boss dies. Returns true when <paramref name="peer"/>
    /// newly witnessed this map (so the caller can include flag <c>0x04</c> in <c>0x01a4</c>).</summary>
    public static async Task<bool> OnMapBossKilled(Player killer, Player peer, MonsterInfo monster, AtlasProgress.Node? node)
    {
        if (!MapStates.TryGetValue(killer.Instance, out var state))
            return false;
        bool active, firstWitness, witnessesMap, conqueror;
        ushort conquerorWitness;
        uint spectatorId;
        lock (state)
        {
            active = state.Active;
            firstWitness = state.FirstWitness;
            witnessesMap = state.WitnessesMap;
            conquerorWitness = state.ConquerorWitness;
            conqueror = IsConqueror(state, monster.VarietyId);
            spectatorId = state.SpectatorId;
        }
        if (!active) return false;

        if (firstWitness && !peer.Character.LeagueQuestFlags.Contains(EnvoyEncounters.LqfMavenBeacon)
            && !ClientHasQuestFlag(peer, "HaveMavenMapDeviceAlteration"))
        {
            lock (state) state.Completed = true;
            await global::Game.DropQuestItem(peer, EnvoyEncounters.MavenBeaconItem, (monster.X, monster.Y), "The Maven");
            if (!ClientHasQuestFlag(peer, "PickUpMavenAlteration"))
                await SetQuestFlags(peer, ["PickUpMavenAlteration"]);
            await PlayMavenDialog(peer, "MavenBossVictory", spectatorId);
            return false;
        }

        if (!peer.Character.LeagueQuestFlags.Contains(EnvoyEncounters.LqfMavenBeacon))
            return false;

        // A citadel's Conqueror comes after the map's own boss, so that boss does not end her watch there.
        if (!conqueror && !witnessesMap) return false;

        var data = WorldOf(PlayerOf(peer)).AccountData;
        ushort areaHash = conqueror ? conquerorWitness : WitnessKeyOf(killer.Layout.Hash);
        bool firstOffAtlas = IsVoidWitnessArea(areaHash) && FirstOffAtlasWitness(peer, data);
        bool added = AddWitnessedArea(data, areaHash);
        lock (state) state.Completed = conqueror || state.ConquerorWitness == 0;
        if (!added) return false;

        int extraWitnessChance = global::Game.MapModsOf(peer)?.Get(Stat.MapMavenCollectsAdditionalRandomMapChancePct) ?? 0;
        if (extraWitnessChance > 0)
        {
            var rng = global::Game.AreaRng(peer);
            int rolls = extraWitnessChance / 100 + (extraWitnessChance % 100 > 0 && rng.Next(100) < extraWitnessChance % 100 ? 1 : 0);
            if (rolls > 0)
            {
                var witnessed = WitnessedAreas(data);
                int minTier = ActiveAtlasFight(peer.Character.LeagueQuestFlags)?.MinMapTier ?? 0;
                var atlas = global::Game.MapDevices?.Atlas;
                var voidstoneSlots = minTier > 0 ? MapTierGate.VoidstoneSlots(peer) : null;
                var candidates = AtlasProgress.Maps
                    .Where(n => n.IsWitnessable && n.AreaHashes.FirstOrDefault() is ushort ah && ah != 0
                        && !witnessed.Contains(ah)
                        && (minTier == 0
                            || atlas?.ByHash16(ah) is { } layout
                                && MapTierGate.TierOf(voidstoneSlots!, layout) >= minTier))
                    .ToList();
                for (int i = 0; i < rolls && candidates.Count > 0; i++)
                {
                    int idx = rng.Next(candidates.Count);
                    var bonusNode = candidates[idx];
                    candidates.RemoveAt(idx);
                    ushort bonusHash = bonusNode.AreaHashes.FirstOrDefault();
                    if (bonusHash != 0 && AddWitnessedArea(data, bonusHash))
                    {
                        var (tangle, cleansing) = AtlasFeature.PrimordialTrackerCounts(data);
                        await Send(peer, AtlasProgress.NodeMessage(bonusNode,
                            bonus: AtlasProgress.BonusCompleted(data).Contains(bonusNode.Id), witnessed: true,
                            tangleCount: tangle, cleansingCount: cleansing),
                            $"0x01a4 The Most Toys extra Maven witness: {bonusNode.Name} ({bonusNode.Id})");
                    }
                }
            }
        }

        var newlyReady = await EvaluateWitnessThresholds(peer, data);
        if (newlyReady.Count > 0)
        {
            bool isVoid = newlyReady.Any(f => f.IsVoid);
            await PlayMavenDialog(peer, isVoid ? "MavenOffAtlasInvitation" : "MavenInvitationToFight", state.SpectatorId);
            Console.WriteLine(
                $"[maven] {peer.Character.Name}: invitation ready: {string.Join(", ", newlyReady.Select(f => f.Id))}");
        }
        else
        {
            await PlayMavenDialog(peer, firstOffAtlas ? "MavenFirstOffAtlasBossVictory"
                : IsVoidWitnessArea(areaHash) ? "MavenOffAtlasBossVictory" : "MavenBossVictory", state.SpectatorId);
        }
        return true;
    }

    /// <summary>Evaluates <c>Atlas1..5</c> and <c>Void1..6</c> witness thresholds and sets ready LQFs
    /// (<c>1019</c> for Atlas, <c>1100..1104, 1161</c> for Void1..6).</summary>
    public static async Task<List<MapBossFights.Invitation>> EvaluateWitnessThresholds(Player player, ISavedData data)
    {
        var readyNow = new List<MapBossFights.Invitation>();
        var witnessed = WitnessedAreas(data);
        var lqfs = player.Character.LeagueQuestFlags;
        var toSet = new List<int>();

        if (ActiveAtlasFight(lqfs) is { } activeAtlas && !lqfs.Contains(LqfAtlasReady))
        {
            if (CountWitnessedAtlasMaps(witnessed) >= activeAtlas.Count)
            {
                toSet.Add(LqfAtlasReady);
                readyNow.Add(activeAtlas);
            }
        }

        if (MapBossFights.Current is { } fights)
        {
            foreach (var inv in fights.Invitations)
            {
                if (!inv.IsVoid || inv.ReadyLeagueFlag <= 0 || inv.WitnessAreaHashes.Count == 0) continue;
                if (lqfs.Contains(inv.ReadyLeagueFlag)) continue;
                if (inv.WitnessAreaHashes.All(witnessed.Contains))
                {
                    toSet.Add(inv.ReadyLeagueFlag);
                    readyNow.Add(inv);
                }
            }
        }

        if (toSet.Count > 0)
            await SetLeagueQuestFlags(player, toSet);
        return readyNow;
    }

    // ---- MavenHub ("The Maven's Crucible") ---------------------------------------------------------------------------

    /// <summary>Decides the arena's fight once and gives the arena its centre object, or sends its state when it is
    /// there. False when the player is no longer in the arena. On an entry, and from the hub tick for a player who
    /// stood in a finished arena while the module was reloaded (<see cref="RestoreCrucible"/>) or whose arena has no
    /// centre object yet; the tick passes <paramref name="skipIfBusy"/>, so a taken gate leaves it to a later tick.</summary>
    static async Task<bool> SetUpCrucible(Player player, CrucibleState state, bool skipIfBusy = false)
    {
        var run = global::Game.MapRunOf(player);
        // Under the gate: an unload meanwhile retires the device at this hold's release instead of leaving a stray one,
        // and two players entering together decide the fight and the arena's middle once, before either makes the device.
        bool entered = false;
        if (skipIfBusy) { if (!state.Gate.Wait(0)) return false; }
        else await state.Gate.WaitAsync();
        try
        {
            if (!state.Retired && InArena(player, state)())
            {
                entered = true;
                if (!state.Initialized)
                {
                    if (PlannedFightOf(run?.ContentData) is { } planned)
                    {
                        state.Fight = planned.Fight;
                        state.PendingBosses = [.. planned.Bosses];
                        state.Planned = true;
                    }
                    else
                        state.Fight = InvitationFor(player, run?.ItemRow ?? 0);
                    state.AreaLevel = CrucibleAreaLevel(state.Fight);
                    state.Center = FindCrucibleCenter(player);
                    RestoreCrucible(state);
                    state.Initialized = true;
                }
                if (state.DeviceId == 0)
                    state.DeviceId = player.TakeObjectId();
                uint deviceId = state.DeviceId;
                // Already there: its create may carry an older state, and a change made while this player entered may
                // have been sent before they stood in the arena, so the device's state now goes to the arena again.
                // Known by the state's own flag, not the area's objects: a create made in the area's frame reaches them
                // only at the frame's end, so a second entry in that frame would create the device again.
                if (state.DeviceCreated)
                    await SendCrucibleDeviceState(player, state, "entry");
                else
                {
                    int smVal = CrucibleDeviceState(state);
                    var device = new QuestObject(state.Center.X, state.Center.Y, CrucibleDeviceComponents)
                    {
                        StateMachine = new StateMachineData([smVal], 0, ["current_state"]),
                        InteractionFlags = smVal is 0 or 2 ? (byte)1 : (byte)0,
                        Scale = 1.75f,
                    };
                    var blob = device.Blob();
                    if (await CreateForArena(player, state, deviceId,
                            () => InstanceEntities.CreateObject(deviceId, InstanceEntities.ObjectTypeHash(CrucibleDeviceType), blob),
                            $"0x02bb MavenBossRushObject 0x{deviceId:x} at ({state.Center.X}, {state.Center.Y}) state={smVal}"))
                    {
                        state.DeviceCreated = true;
                        var wakeZone = InstanceProtocol.EnterWakeZone(deviceId);
                        await ForArenaPeers(player, state, "entry (device wake zone)",
                            peer => SendRecordForArena(peer, state, deviceId, wakeZone, null));
                    }
                }
            }
        }
        finally { ReleaseCrucibleGate(state); }
        return entered;
    }

    static async Task EnterMavenHub(Player player)
    {
        var state = CrucibleStates.GetValue(player.Instance, static instance => new CrucibleState(instance));
        var run = global::Game.MapRunOf(player);
        // Not in the arena any more under the gate (left meanwhile): nothing of it is theirs to set up.
        if (!await SetUpCrucible(player, state) || _unloaded || state.Retired) return;

        bool hasObserver;
        lock (player.Npcs)
            hasObserver = player.Npcs.Values.Any(n => string.Equals(n.Npc.Id, MavenObserverNpcId, StringComparison.Ordinal));
        if (!hasObserver && global::Game.Npcs.Find(MavenObserverNpcId) is { Supported: true } observer)
        {
            var at = player.Layout.Near((state.Center.X, state.Center.Y - 12));
            await global::Game.SpawnNpc(player, observer, at.X, at.Y, 0f);
        }

        if (!state.Started && (run is null || Saves.SaveNames.Equals(run.Owner, CharacterName(player))))
            await PrepareCrucibleBosses(player, state);
        else if (!state.Completed)
            await RestoreStasisPods(player, state);
        await FlushQuestFlags(player, "MavenHub entry");
        if (!state.Started)
            await PlayMavenDialog(player, "MavenIntroMultiBossArena");
    }

    internal static async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != MavenHubAreaId) return false;
        if (!CrucibleStates.TryGetValue(player.Instance, out var state) || state.DeviceId != use.TargetId)
            return false;
        if (state.Completed && state.RewardClaimed) return true;
        if (!state.Completed && state.Started) return true;

        var run = global::Game.MapRunOf(player);
        if (run is not null && !Saves.SaveNames.Equals(run.Owner, CharacterName(player)))
        {
            await PlayerOf(player).Tell(state.Completed
                ? "Only the map owner can claim the Maven's Crucible rewards."
                : "Only the map owner can activate the Maven's Crucible.");
            return true;
        }

        if (!global::Game.TryBeginObjectWalk(player, requestedAt, state.Center.X, state.Center.Y, CrucibleDeviceReach, out var walk))
            return true;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await global::Game.AreaDelay(player, arrive - now);
        if (!global::Game.PlayerActionCurrent(player, action)) return true;

        if (state.Completed)
        {
            if (!state.RewardClaimed)
                await ClaimCrucibleReward(player, state);
            return true;
        }

        if (state.Started) return true;
        await StartCrucibleFight(player, state);
        return true;
    }

    // Estimated (no client value; the user's rule, 2026-12-26): the click releases 3 bosses picked at random, then one more
    // every 7 seconds; whenever a boss dies with fewer than 3 out, another breaks out at once. Every break-out, by the
    // timer or by a kill, starts the 7 seconds over.
    const double CrucibleReleaseSeconds = 7.0;
    const int CrucibleBossesOut = 3;
    // How often the hub tick counts the bosses for a death no kill reported (not a client value; kills act at once).
    const double CrucibleSurveySeconds = 0.5;
    // maven_fight_layout_override: the client shows "releases all Bosses at once" from 10 up (the mods roll 19, 26-28).
    const int MavenFightLayoutReleaseAll = 10;

    internal static async Task StartCrucibleFight(Player player, CrucibleState state)
    {
        await PrepareCrucibleBosses(player, state);
        // One start however many players click at once: the check and the mark go together under the state's gate. So
        // does everything read from the clicker (the map's mods): after the sends below the clicker may stand elsewhere.
        await state.Gate.WaitAsync();
        try
        {
            // The clicker must still stand in this arena: the staging awaited its sends.
            if (state.Started || _unloaded || !ReferenceEquals(CrucibleRunner(player, state), player)) return;
            if (state.StagedBosses.Count == 0)
            {
                // No client string fits ("This Maven invitation is not ready." is the map device's); the device stays.
                Console.WriteLine($"[maven] {player.Connection.Remote} used the Crucible ({state.Fight?.Id ?? "Atlas"}): no boss waits in a pod, "
                    + (state.PendingBosses.Count == 0
                        ? "the arena has no boss it can build (or its planned list went with a module reload)"
                        : $"none of its {state.PendingBosses.Count} bosses could be staged"));
                return;
            }
            // All at once: the Atlas keystone (maven_release_all_bosses_at_once) or an invitation mod "Maven releases all
            // Bosses at once" (MapMonsterAllBossesAtOnceMaven/...Void/...Feared/...Hidden: maven_fight_layout_override).
            var mods = global::Game.MapModsOf(player);
            state.ReleaseAll = mods?.Get(Stat.MavenReleaseAllBossesAtOnce) > 0
                || mods?.Get(Stat.MavenFightLayoutOverride) >= MavenFightLayoutReleaseAll;
            // The opening release is owed from here: this click's release pays it, else (the clicker left meanwhile)
            // the hub tick of whoever stands in the arena next.
            state.OpeningPending = true;
            state.Started = true;
        }
        finally { ReleaseCrucibleGate(state); }
        // The module unloaded meanwhile: the retirement took the bosses and the device off.
        if (_unloaded || state.Retired) return;
        await SyncCrucibleDevice(player, state, "started");
        // Whoever stands in the arena now (the clicker may have left during the sync), each checked again at its turn.
        foreach (var peer in ArenaPeers(player, state))
        {
            if (!InArena(peer, state)()) continue;
            try { await FlushQuestFlags(peer, "Maven Crucible started"); }
            catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
            catch (Exception ex) { LogCruciblePeerFailure("start", peer, ex); }
        }
        await ReleaseNextCrucibleBosses(player, state, CrucibleRelease.Click);
    }

    /// <summary>The player still stands in the Crucible's own instance and the module is still loaded: the check every
    /// send after an await makes, at its send gate.</summary>
    static Func<bool> InArena(Player player, CrucibleState state) => () =>
        !_unloaded && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, state.Instance);

    /// <summary><see cref="InArena(Player, CrucibleState)"/> for an update to the Crucible's object <paramref name="id"/>,
    /// which also needs the player's client to have it. A predictive client's update off the area's frame goes straight
    /// out (<c>SendWorldRecord</c>), ordered after no create it has not had yet: one that has just joined counts as in the
    /// arena (<c>PlayerSent</c>) before its first frame brings it the arena's objects. A lockstep client's update, and one
    /// in the area's frame, waits for the object's create.</summary>
    static Func<bool> InArena(Player player, CrucibleState state, uint id)
    {
        var inArena = InArena(player, state);
        return () => inArena() && ClientHas(player, id);
    }

    /// <summary>The update to object <paramref name="id"/> waits for its create on <paramref name="player"/>'s client, or
    /// the client has it: see <see cref="InArena(Player, CrucibleState, uint)"/>.</summary>
    static bool ClientHas(Player player, uint id) => player.Connection.LockstepClient
        || player.Area.Owned && player.Connection.WorldOutput.Started
        || player.Connection.WorldOutput.HasDirect(id) || player.Connection.IsAreaObjectPublished(id);

    /// <summary>One peer's share of a start, completion or claim failed with more than a lost connection: logged, and the
    /// loop goes on, so every other peer still gets theirs.</summary>
    static void LogCruciblePeerFailure(string step, Player peer, Exception ex) =>
        Console.WriteLine($"[maven] Crucible {step} failed for {CharacterName(peer)}: {ex}");

    /// <summary>A send to <paramref name="peer"/> failed because their connection is gone, not because the send is
    /// wrong: the socket's own errors, and the cancel or invalid-operation a send meets on a connection that has ended
    /// or is on its way out. Passed over quietly; anything else is logged or retried by its caller.</summary>
    static bool IsOutputFailure(Player peer, Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException
        || ex is OperationCanceledException or InvalidOperationException
            && (peer.Closed || peer.LeavingArea || peer.Connection.WorldOutput.Closed || peer.Connection.Ended.Task.IsCompleted);

    /// <summary>The players standing in the Crucible's own instance now, through <see cref="CrucibleRunner"/>: empty when
    /// nobody is. Every peer list taken after an await comes from here, never from the caller, who may have left.</summary>
    static List<Player> ArenaPeers(Player preferred, CrucibleState state) =>
        CrucibleRunner(preferred, state) is { } runner ? [.. InstancePeers(runner)] : [];

    /// <summary>Every arena-wide send of the Crucible: <paramref name="send"/> for the players in the arena now
    /// (<see cref="ArenaPeers"/>), each peer on its own catch, so one peer's broken connection never stops the others'
    /// sends nor the step that made them. A lost connection passes quietly; anything else goes to
    /// <paramref name="failed"/>, else is logged. In the area's frame one send reaches the whole area, so the peers in it
    /// share one: the first whose send went out (<paramref name="send"/> returned true). A peer in the frame that is
    /// closing, throws or whose send was turned away leaves the next one in the frame to make it; a peer outside the
    /// frame always gets their own.</summary>
    static async Task ForArenaPeers(Player preferred, CrucibleState state, string step, Func<Player, Task<bool>> send,
        Action<Player, Exception>? failed = null)
    {
        // As Game.SendToAreaMembers: a send scoped to one viewer is never shared.
        bool scoped = ViewOf.Value is not null;
        bool shared = false;
        foreach (var peer in ArenaPeers(preferred, state))
        {
            if (peer.Closed || peer.LeavingArea || peer.Connection.WorldOutput.Closed) continue;
            bool framed = !scoped && peer.Area.Owned && peer.Connection.WorldOutput.Started;
            if (framed && shared) continue;
            try
            {
                if (await send(peer) && framed) shared = true;
            }
            catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
            catch (Exception ex)
            {
                if (failed is not null) failed(peer, ex);
                else LogCruciblePeerFailure(step, peer, ex);
            }
        }
    }

    /// <summary>One update to the Crucible's object <paramref name="id"/> for <paramref name="peer"/>, as
    /// <see cref="ForArenaPeers"/> sends it: true when it went out. <paramref name="still"/> adds to the peer's own
    /// check (<see cref="InArena(Player, CrucibleState, uint)"/>).</summary>
    static Task<bool> SendRecordForArena(Player peer, CrucibleState state, uint id, byte[] record, string? log,
        Func<bool>? still = null)
    {
        var inArena = InArena(peer, state, id);
        return global::Game.SendWorldRecordsResult(peer, id, () => [record], log,
            still is null ? inArena : () => inArena() && still());
    }

    /// <summary>The device's <c>current_state</c> as the fight stands on the server: 0 ready, 1 fighting, 2 the reward
    /// waits to be claimed, 3 claimed (or nothing to claim). Under the gate.</summary>
    static int CrucibleDeviceState(CrucibleState state) =>
        state.Completed ? (state.RewardClaimed ? 3 : 2) : state.Started ? 1 : 0;

    /// <summary>Sends the device's state, derived from the fight (<see cref="CrucibleDeviceState"/>), to every player in
    /// the arena now. Under the gate, so the sends follow one another in the gate's order and each carries the state as it
    /// stands then. Every change to that state is made under the gate except the completion's settle of
    /// <see cref="CrucibleState.Reward"/> (a compare-and-swap outside it, so the hub tick's completion never waits),
    /// which only turns the undecided reward into claimable or none and is followed by its own sync, so the last send
    /// still carries the latest state.</summary>
    static async Task SendCrucibleDeviceState(Player runner, CrucibleState state, string why)
    {
        // Cleared before the state is read, with a full barrier between: a completion that settles the reward and then
        // finds the gate taken (so marks the sync waiting) is either seen by the read below or keeps its mark.
        state.DeviceSyncWaiting = false;
        Thread.MemoryBarrier();
        uint deviceId = state.DeviceId;
        if (deviceId == 0 || state.Retired || _unloaded) return;
        int sm = CrucibleDeviceState(state);
        var update = InstanceEntities.StateMachineUpdate(deviceId, CrucibleStateMachineComponentIndex,
            new StateMachineData([sm], 0, ["current_state"]));
        string log = $"0x02bc MavenBossRushObject 0x{deviceId:x} current_state={sm} ({why})";
        // A peer's send that failed with more than a lost connection leaves the sync owed (the hub tick's catch-up tries again), logged once per state like that retry.
        // So does a peer that has just joined, before its first frame brings it the device: the area keeps only the
        // updates a send reached, so with nobody else in the arena its first frame would bring the state before this one.
        // The retry time is read before the sends: the runner may have left for another area by the time one returns.
        double retryAt = CrucibleRetryTime(runner, state);
        await ForArenaPeers(runner, state, "device state", peer =>
            {
                if (InArena(peer, state)() && !ClientHas(peer, deviceId))
                {
                    Volatile.Write(ref state.DeviceSyncRetryAt, retryAt);
                    state.DeviceSyncWaiting = true;
                    return Task.FromResult(false);
                }
                return SendRecordForArena(peer, state, deviceId, update, log);
            },
            (peer, ex) =>
            {
                // A failure swallowed here never reaches the tick's catch, so the retry wait is set here too.
                Volatile.Write(ref state.DeviceSyncRetryAt, retryAt);
                state.DeviceSyncWaiting = true;
                if (state.DeviceSyncFailureLogged) return;
                state.DeviceSyncFailureLogged = true;
                Console.WriteLine($"[maven] Crucible device state send failed for {CharacterName(peer)} (tried again every {CrucibleRetrySeconds} s, logged once): {ex}");
            });
    }

    /// <summary>Brings the device in line with the server after a change to the fight (its start, completion or claim),
    /// through whoever stands in the arena. With <paramref name="skipIfBusy"/> (the hub tick, which must not wait) a taken
    /// gate leaves the send to the next tick (<see cref="CrucibleState.DeviceSyncWaiting"/>).</summary>
    static async Task SyncCrucibleDevice(Player player, CrucibleState state, string why, bool skipIfBusy = false)
    {
        if (skipIfBusy) { if (!state.Gate.Wait(0)) { state.DeviceSyncWaiting = true; return; } }
        else await state.Gate.WaitAsync();
        try
        {
            if (state.Retired || _unloaded) return;
            // Nobody in the arena: whoever enters next gets the device's state on entry.
            if (CrucibleRunner(player, state) is not { } runner) { state.DeviceSyncWaiting = false; return; }
            await SendCrucibleDeviceState(runner, state, why);
        }
        finally { ReleaseCrucibleGate(state); }
    }

    /// <summary>Creates one of the Crucible's shared objects (the device, a pod, a line) for every player in the arena. A
    /// create sent from outside the area's frame (an entry, a click, a kill) reaches only the client it is sent to, and
    /// the area keeps it only for players who enter later, so each player present gets their own; in the frame one send
    /// reaches the whole area (<see cref="Game.SendToAreaMembers"/>). True when anyone got it.</summary>
    static async Task<bool> CreateForArena(Player runner, CrucibleState state, uint id, Func<byte[]?> create, string? log,
        bool wake = false)
    {
        // True once any peer's create went out, whatever a later peer's send does.
        bool sent = false;
        await ForArenaPeers(runner, state, "create", async peer =>
        {
            if (!await global::Game.SendWorldCreate(peer, id, create, log, InArena(peer, state), wake: wake, awaitBirth: false))
                return false;
            return sent = true;
        });
        return sent;
    }

    /// <summary>Removes one of the Crucible's shared objects for every player in the arena (see <see cref="CreateForArena"/>).</summary>
    static Task RemoveForArena(Player runner, CrucibleState state, uint id) =>
        ForArenaPeers(runner, state, "removal",
            peer => InArena(peer, state)() ? global::Game.TrySendWorldRemoval(peer, id) : Task.FromResult(false));

    /// <summary>Who stands in the Crucible's own instance now: <paramref name="preferred"/> if still there, else another
    /// player in it; null when nobody is. Everything after an await resolves the area, its clock and its peers through
    /// this, never through the caller's <see cref="Player.Area"/>: the caller may have left meanwhile.</summary>
    static Player? CrucibleRunner(Player preferred, CrucibleState state) =>
        global::Game.LiveAreaPlayer(preferred, state.Instance);

    /// <summary>Nothing waits in a pod and no boss of the fight is alive in <paramref name="area"/>. Under the gate.</summary>
    static bool CrucibleCleared(CrucibleState state, GameArea area) =>
        state.StagedBosses.Count == 0 && !state.BossIds.Any(id => CrucibleBossAlive(area, id));

    /// <summary>A boss of the fight still holds its place: in the area's monsters, or out of them for a while (dormant,
    /// buried), and not dead. Hostility and the remaining-monster count play no part: only a confirmed death, or a boss
    /// gone from both, frees its place. The one rule for the count, the kill's recount, the release and the clear.</summary>
    static bool CrucibleBossAlive(GameArea area, uint id) =>
        FindCrucibleBoss(area, id, out var boss) && !boss.Dead && boss.Life > 0;

    /// <summary>A boss of the fight wherever the area keeps it: its monsters, else its dormant roster.</summary>
    static bool FindCrucibleBoss(GameArea area, uint id,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SpawnedMonster? boss) =>
        area.Monsters.TryGetValue(id, out boss) || area.DormantRoster.TryGetValue(id, out boss);

    /// <summary>Completes the fight once it is cleared (<see cref="CrucibleCleared"/>): after every break-out and kill,
    /// so a release that found every waiting boss dead or gone still ends the fight. The loot falls where the last boss
    /// seen dead fell (<see cref="CrucibleState.LastDeathAt"/>, set by the kill and by the hub tick's count, whichever
    /// sees the death first), else at the centre. With <paramref name="skipIfBusy"/> (the hub tick, which must not wait)
    /// a taken gate means "look again at the next count".</summary>
    static async Task CompleteCrucibleIfCleared(Player player, CrucibleState state, bool skipIfBusy = false)
    {
        if (!state.Started || state.Completed || _unloaded) return;
        bool cleared;
        (int X, int Y) dropAt;
        if (skipIfBusy) { if (!state.Gate.Wait(0)) return; }
        else await state.Gate.WaitAsync();
        try
        {
            if (!state.Started || state.Completed || _unloaded || CrucibleRunner(player, state) is not { } live) return;
            cleared = CrucibleCleared(state, live.Area);
            dropAt = state.LastDeathAt ?? state.Center;
        }
        finally { ReleaseCrucibleGate(state); }
        if (cleared) await CompleteCrucibleFight(player, state, dropAt, skipIfBusy);
    }

    /// <summary>The hub tick of a started Crucible. Looks at what is due (an emerge or effect ending, the opening, the
    /// timer, or the next count) under the gate, and never waits for it: a busy gate is tried next tick. The
    /// count (<see cref="CountCrucibleBosses"/>) is what notices a kill the kill handler never saw (nobody stood in the
    /// arena, the boss died unseen); it then keeps 3 out or completes the fight, the same as a kill would.</summary>
    static async Task CrucibleTick(Player p, CrucibleState state, double now)
    {
        // The retries run after the tick's own work, whatever it did: a retry that keeps failing never stops the lines,
        // the faded pods and the emerges from ending, nor the count.
        try { await CrucibleTickWork(p, state, now); }
        finally { await RetryCrucibleTickJobs(p, state, now); }
    }

    /// <summary>The jobs a completion left to the hub tick, each on its own hold of the gate and its own catch: the loot
    /// still owed (<see cref="DropCrucibleLoot"/>, which never drops a part twice) and a device state send that found the
    /// gate taken. One that throws waits a second before the next try and is logged once per state.</summary>
    static async Task RetryCrucibleTickJobs(Player p, CrucibleState state, double now)
    {
        if (state.LootWaiting && now >= Volatile.Read(ref state.LootRetryAt))
        {
            try { await DropCrucibleLoot(p, state, skipIfBusy: true); }
            catch (Exception ex)
            {
                Volatile.Write(ref state.LootRetryAt, now + CrucibleRetrySeconds);
                if (!state.LootFailureLogged)
                {
                    state.LootFailureLogged = true;
                    Console.WriteLine($"[maven] Crucible loot drop failed (tried again every {CrucibleRetrySeconds} s, logged once): {ex}");
                }
            }
        }
        if (state.DeviceSyncWaiting && now >= Volatile.Read(ref state.DeviceSyncRetryAt))
        {
            try { await SyncCrucibleDevice(p, state, "catch-up", skipIfBusy: true); }
            catch (Exception ex)
            {
                Volatile.Write(ref state.DeviceSyncRetryAt, now + CrucibleRetrySeconds);
                if (!state.DeviceSyncFailureLogged)
                {
                    state.DeviceSyncFailureLogged = true;
                    Console.WriteLine($"[maven] Crucible device catch-up failed (tried again every {CrucibleRetrySeconds} s, logged once): {ex}");
                }
            }
        }
    }

    // How long a tick job that threw waits before its next try (not a client value).
    const double CrucibleRetrySeconds = 1.0;

    /// <summary>When a tick job is next due, on the arena's own clock (<see cref="CrucibleRunner"/>): a player who has
    /// left stands on another area's clock, which may run far ahead of the arena's. Nobody in the arena: at once.</summary>
    static double CrucibleRetryTime(Player preferred, CrucibleState state) =>
        CrucibleRunner(preferred, state) is { } runner ? global::Game.AreaTime(runner) + CrucibleRetrySeconds : 0;

    static async Task CrucibleTickWork(Player p, CrucibleState state, double now)
    {
        if (!state.Gate.Wait(0)) return;
        bool release = false, complete = false;
        try
        {
            if (_unloaded || state.Retired || !InArena(p, state)()) return;
            EndCrucibleEmerges(p.Area, state, now);
            await ExpireCrucibleEffects(p, state, now);
            if (!state.Completed && (state.OpeningPending || now >= state.NextReleaseAt || now >= state.NextSurveyAt))
            {
                state.NextSurveyAt = now + CrucibleSurveySeconds;
                int living = CountCrucibleBosses(state, p.Area, now);
                if (state.StagedBosses.Count > 0)
                    release = state.OpeningPending || living < CrucibleBossesOut || now >= state.NextReleaseAt;
                else complete = living == 0;
            }
        }
        finally { ReleaseCrucibleGate(state); }
        if (release) await ReleaseNextCrucibleBosses(p, state, CrucibleRelease.Tick, skipIfBusy: true);
        else if (complete) await CompleteCrucibleIfCleared(p, state, skipIfBusy: true);
    }

    /// <summary>Counts the fight's living bosses in <paramref name="area"/>, and takes the dead and the gone off
    /// <see cref="CrucibleState.BossIds"/>, noting where a dead one fell. Under the gate.</summary>
    static int CountCrucibleBosses(CrucibleState state, GameArea area, double now)
    {
        int living = 0;
        List<uint>? ended = null;
        foreach (uint id in state.BossIds)
        {
            // Out of the area's monsters for a while (dormant, buried) is not dead: it still holds its place.
            if (FindCrucibleBoss(area, id, out var boss))
            {
                if (CrucibleBossAlive(area, id)) { living++; continue; }
                // No death time is kept on a monster, so several deaths in one count fall in set order; the kill
                // handler, which runs after the count for each death it hears of, puts its own position over this one.
                var at = boss.Walk.Position(now);
                state.LastDeathAt = ((int)MathF.Round(at.X), (int)MathF.Round(at.Y));
            }
            (ended ??= []).Add(id);
        }
        if (ended is not null)
            foreach (uint id in ended)
            {
                state.BossIds.Remove(id);
                state.CountedDead.Add(id);
            }
        return living;
    }

    /// <summary>Removes the lines and faded pods whose time is up, for everyone in the arena. Under the gate.</summary>
    static async Task ExpireCrucibleEffects(Player runner, CrucibleState state, double now)
    {
        for (int i = state.ReleaseEffects.Count - 1; i >= 0; i--)
        {
            if (state.ReleaseEffects[i].Ends > now) continue;
            uint id = state.ReleaseEffects[i].Id;
            state.ReleaseEffects.RemoveAt(i);
            await RemoveForArena(runner, state, id);
        }
    }

    /// <summary>The bosses of the list the server can build. A boss it cannot is left out of the fight with a log line:
    /// the fight goes on with the rest and is won when they die; with none left it does not start.</summary>
    static List<string> BuildableBosses(MapBossFights.Invitation? fight, List<string> bosses)
    {
        var buildable = new List<string>(bosses.Count);
        foreach (string id in bosses)
        {
            if (global::Game.Monsters.Find(id) is { Supported: true } variety && variety.Id == id) buildable.Add(id);
            else Console.WriteLine($"[maven] {fight?.Id ?? "Atlas"}: boss {id} left out, the server cannot build it");
        }
        if (bosses.Count > 0 && buildable.Count == 0)
            Console.WriteLine($"[maven] {fight?.Id ?? "Atlas"}: no boss can be built; the fight will not start");
        return buildable;
    }

    static async Task PrepareCrucibleBosses(Player player, CrucibleState state)
    {
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea && !_unloaded;
        await state.Gate.WaitAsync();
        try
        {
            if (!Current() || state.Started) return;
            if (!state.Planned)
            {
                state.PendingBosses = BuildableBosses(state.Fight, ResolveCrucibleBosses(player, state.Fight));
                state.Planned = true;
            }
            int total = state.PendingBosses.Count;
            var spots = CrucibleBossSpots(player, state.Center);
            double ringRadius = spots.Count > 0
                ? spots.Average(at => Math.Sqrt((double)(at.X - state.Center.X) * (at.X - state.Center.X)
                    + (double)(at.Y - state.Center.Y) * (at.Y - state.Center.Y)))
                : CrucibleRingRadius;
            double ringStart = spots.Count > 0 ? Math.Atan2(spots[0].Y - state.Center.Y, spots[0].X - state.Center.X) : 0;
            Console.WriteLine(spots.Count >= total && spots.Count > 0
                ? $"[maven] crucible: {total} bosses on {spots.Count} arena boss points around ({state.Center.X}, {state.Center.Y})"
                : spots.Count > 0
                    ? $"[maven] crucible: {total} bosses for {spots.Count} arena boss points, on a {ringRadius:0}-cell ring around ({state.Center.X}, {state.Center.Y})"
                    : $"[maven] crucible: no arena boss points, {total} bosses on an estimated {CrucibleRingRadius}-cell ring");
            for (int index = 0; index < total && Current(); index++)
            {
                if (state.StagedBosses.ContainsKey(index))
                {
                    await RestoreStasisPod(player, state, index, Current);
                    continue;
                }
                string varietyId = state.PendingBosses[index];
                if (global::Game.Monsters.Find(varietyId) is not { Supported: true } variety || variety.Id != varietyId)
                    continue;
                // The orb at the point itself (the points sit at the platform's rim, maybe past it; on the fallback
                // ring, around the centre), the boss in front of it toward the centre, facing away from it. With more
                // bosses than points (a fight of witnessed maps holds every boss of each map), the ring at the points'
                // own distance, starting at the first one, so no two orbs share a point.
                (int X, int Y) orb;
                if (spots.Count >= total)
                {
                    orb = spots[index * spots.Count / total];
                }
                else
                {
                    double angle = Math.Tau * index / total + ringStart;
                    orb = (state.Center.X + (int)Math.Round(Math.Cos(angle) * ringRadius),
                        state.Center.Y + (int)Math.Round(Math.Sin(angle) * ringRadius));
                }
                float towardX = state.Center.X - orb.X, towardY = state.Center.Y - orb.Y;
                float toward = MathF.Sqrt(towardX * towardX + towardY * towardY);
                (float forwardX, float forwardY) = toward > 0 ? (towardX / toward, towardY / toward) : (0f, 1f);
                (int X, int Y) Along(float cells) => ((int)MathF.Round(orb.X + forwardX * cells),
                    (int)MathF.Round(orb.Y + forwardY * cells));
                // The first floor cell on that line at least the fade's reach plus the fitted body's from the orb (plus
                // half a cell's diagonal, so rounding never brings it closer): the boss fights from where it stood once
                // freed.
                float nearest = (StasisFadeReachWorld + HeldBossFit(variety).Reach) / WorldUnitsPerCell + 0.71f;
                // Checked first for the boss's own footprint, as its walk uses (SpawnMonster's bodySize); at least 1, plain walkable
                // floor (clearance 0 also passes unwalkable cells).
                int footprint = Math.Clamp(variety.ObjectSize - 1, 1, 127);
                (int X, int Y)? floor = null;
                // At each size, first the line as far as the centre (the first floor cell is the nearest one the fade
                // cannot reach), then square rings outward from where the line starts, up to CrucibleFloorSearchCells,
                // whose facing and offset below still draw the body on the orb, though the fade may then hide part of it.
                // A boss that fits nowhere at its whole footprint tries again at half of it,
                // down to plain walkable floor: it stands still in its orb until freed, and its walk from there checks its
                // own room. None at all: this boss stays out of the fight, as one that cannot be built.
                bool onLine = false;
                int fit = footprint;
                for (; ; fit /= 2)
                {
                    for (int extra = 0; nearest + extra <= Math.Max(toward, nearest) && floor is null; extra++)
                    {
                        var cell = Along(nearest + extra);
                        if (player.Layout.WalkableFor(cell.X, cell.Y, fit)) floor = cell;
                    }
                    onLine = floor is not null;
                    var start = Along(nearest);
                    for (int r = 1; r <= CrucibleFloorSearchCells && floor is null; r++)
                        for (int d = -r; d <= r && floor is null; d++)
                            foreach (var cell in (ReadOnlySpan<(int X, int Y)>)[(start.X + d, start.Y - r), (start.X + d, start.Y + r),
                                (start.X - r, start.Y + d), (start.X + r, start.Y + d)])
                                if (player.Layout.WalkableFor(cell.X, cell.Y, fit))
                                {
                                    floor = cell;
                                    break;
                                }
                    if (floor is not null || fit <= 1) break;
                }
                if (!onLine || fit != footprint)
                    Console.WriteLine($"[maven] {player.Character.Name}: Crucible orb {orb} for {variety.Name}: "
                        + (floor is { } near
                            ? $"waits at {near}{(onLine ? "" : ", off the line to the centre")}"
                                + (fit != footprint ? $", on floor for a body of {fit} (its own is {footprint})" : "")
                            : "no floor near the orb; it stays out of the fight"));
                if (floor is not { } pos) continue;
                // From the rounded cells, so the body is drawn on the orb exactly.
                float awayX = pos.X - orb.X, awayY = pos.Y - orb.Y;
                float facing = MathF.Atan2(awayX, -awayY);
                float offset = MathF.Sqrt(awayX * awayX + awayY * awayY) * WorldUnitsPerCell;
                int slot = index;
                uint spawned = 0;
                // Already risen: a buried boss is outside the area's monsters, where neither the stasis nor its release
                // reaches it. Established: the cell itself, even off the floor; a proposed spot would move it and its
                // drawn body off its orb.
                // Made by a player whose frames have begun, when there is one (StagingSpawner), and by the next if that one
                // left before the boss was made. The work may wait for the area's frame: it looks again whether its
                // maker still stands in the arena, since a maker who has gone on would make the boss where they are now.
                HashSet<Player> tried = [];
                while (spawned == 0 && Current() && StagingSpawner(player, state, tried) is { } spawner)
                    try
                    {
                        await OnAreaFrame(spawner, () => !InArena(spawner, state)() || !ReferenceEquals(spawner.Area, player.Area)
                            ? Task.CompletedTask
                            : global::Game.SpawnMonster(spawner, variety, state.AreaLevel,
                            MonsterRarity.Unique, pos.X, pos.Y,
                            placement: global::Game.MonsterPlacement.Established, rotation: facing,
                            currentAction: null, log: true, alone: false, unrisen: false, ownedCurrent: Current,
                            noBodyUntilReleased: true,
                            // The stasis shader (cosmic_morph, MavenStasisOrbData) draws each vertex at origin + scale * (pos -
                            // origin), moved offset world units behind the entity (local +Y); the client reads both from these two
                            // variables (0x141632270) and nothing else sets them (unset, the boss collapses to a point). The
                            // shrink that fits the boss in its orb goes here, not in its actor scale; the orb is raised to its
                            // middle. Held without its worn armour (HeldGear), given back at the break-out.
                            shape: o => o with { Variables = [.. o.Variables, EntityVariable.Float("stasis_orb_offset", offset),
                                EntityVariable.Float("stasis_monster_scale", HeldBossStasisScale(variety,
                                    o.Stats?.FirstOrDefault(stat => stat.Key == Stat.ActorScalePlusPct).Value ?? 0))],
                                Equipped = HeldGear(o.Equipped) },
                            // Made under the gate: even a boss made as the module unloads goes on StagedBosses, where the
                            // retirement at this gate's release takes it off again.
                            owned: (id, boss) =>
                            {
                                spawned = id;
                                state.StagedBosses.Add(slot, (id, boss.EntranceGrace, 0, orb));
                                boss.EntranceGrace = true;
                                boss.ScriptHeld = true;
                                boss.BusyUntil = double.PositiveInfinity;
                                boss.NonTargetable = true;
                                // No visual override: maven_boss_stasis's buff class (BuffDefinitions Id2 MavenBossStasisVisual)
                                // is built into the client, which hides the boss's own mesh and draws it with
                                // stasis_pod/monster_stasis.epk (screen-projected starfield, no stretching on sharp meshes). Set
                                // here, it goes in the boss's create and in every create sent again (InCreate): the class builds
                                // that look only at the entity's activation.
                                spawner.Area.Buffs.Set(id, new(AtlasBosses.MavenStasisBuffRow, id) { InCreate = true });
                                global::Game.SetStats(spawner, id, HeldBossStats);
                            }));
                    }
                    // Another player made it and their connection ended on the way: the next maker tries, the
                    // entering player last. The entering player's own failure ends the staging as before.
                    catch (Exception ex) when (!ReferenceEquals(spawner, player) && IsOutputFailure(spawner, ex)) { }
                if (spawned != 0 && Current() && state.StagedBosses.TryGetValue(slot, out var staged) && staged.Id == spawned)
                {
                    RetireStagedPod(player, state, slot);
                    uint pod = await SpawnStasisPod(player, state, orb, pos, facing, variety);
                    if (state.StagedBosses.TryGetValue(slot, out var again) && again.Id == spawned)
                        state.StagedBosses[slot] = again with { Pod = pod };
                }
            }
        }
        finally { ReleaseCrucibleGate(state); }
    }

    // Who makes a held boss. A monster made for a player whose frames have not begun (the owner, still entering) is
    // written to that client alone, and the area gives its monsters to a client only as it joins: a player already in
    // the arena would see the orbs without their bosses. Made by a player whose frames have begun, it goes to every
    // client in the area's frame, and to the owner with the area's other monsters as they join. Null: nobody is left
    // to try.
    static Player? StagingSpawner(Player player, CrucibleState state, HashSet<Player> tried)
    {
        if (!player.Connection.WorldOutput.Started)
            foreach (var peer in ArenaPeers(player, state))
                if (!ReferenceEquals(peer, player) && ReferenceEquals(peer.Area, player.Area) && InArena(peer, state)()
                    && peer.Connection.WorldOutput.Started && !peer.Connection.WorldOutput.Closed && tried.Add(peer))
                    return peer;
        return tried.Add(player) ? player : null;
    }

    // In the area's frame, where a world send is the area's and reaches every client in it.
    static async Task OnAreaFrame(Player player, Func<Task> work)
    {
        if (player.Area.Driven && !player.Area.Owned) await player.Frames.Run(work);
        else await work();
    }

    /// <summary>On an entry that does not stage (a guest of the map owner, or anyone once the fight has started), still
    /// gives each boss waiting in its pod a pod it is missing.</summary>
    static async Task RestoreStasisPods(Player player, CrucibleState state)
    {
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea && !_unloaded;
        await state.Gate.WaitAsync();
        try
        {
            if (!Current() || state.Completed) return;
            foreach (int slot in state.StagedBosses.Keys.ToArray())
                if (Current()) await RestoreStasisPod(player, state, slot, Current);
        }
        finally { ReleaseCrucibleGate(state); }
    }

    /// <summary>A slot staged without its pod (the player left between the boss and the pod, or the send failed): its boss,
    /// if still standing, gets its pod back behind it. Under the state's gate.</summary>
    static async Task RestoreStasisPod(Player player, CrucibleState state, int slot, Func<bool> current)
    {
        if (!state.StagedBosses.TryGetValue(slot, out var waiting)) return;
        // The slot's own record of its pod, not the area's objects: a pod is set on the slot only once its create went
        // out (SpawnStasisPod) and taken off with every fade, retirement or replacement, while a create made in the area's
        // frame reaches the area's objects only at the frame's end, so a second entry in that frame would pod it again.
        // A player who enters later gets the pod from the area's records.
        if (waiting.Pod != 0) return;
        if (!FindCrucibleBoss(player.Area, waiting.Id, out var held) || !CrucibleBossAlive(player.Area, waiting.Id)) return;
        var at = held.Walk.Position(global::Game.AreaTime(player));
        if (!current()) return;
        (int X, int Y) boss = ((int)MathF.Round(at.X), (int)MathF.Round(at.Y));
        uint pod = await SpawnStasisPod(player, state, waiting.Orb, boss,
            MathF.Atan2(boss.X - waiting.Orb.X, waiting.Orb.Y - boss.Y), held.Variety);
        if (pod != 0 && state.StagedBosses.TryGetValue(slot, out var again) && again.Id == waiting.Id)
            state.StagedBosses[slot] = again with { Pod = pod };
    }

    /// <summary>Before a slot gets a new pod: retires the pod it holds, if any, and clears it, so a replaced pod is never
    /// left without anyone to fade, expire or retire it. Under the state's gate.</summary>
    static void RetireStagedPod(Player player, CrucibleState state, int slot)
    {
        if (!state.StagedBosses.TryGetValue(slot, out var staged) || staged.Pod == 0) return;
        ArenaHazards.RetireObjects(player.Area, [staged.Pod]);
        state.StagedBosses[slot] = staged with { Pod = 0 };
    }

    /// <summary>A stasis pod at <paramref name="at"/> around the drawn body of the waiting boss standing at
    /// <paramref name="boss"/>, turned as the boss is, for every player in the arena and in the area's objects so a player
    /// who enters later sees it too. Each player's send checks that they still stand in the arena. Under the gate.</summary>
    static async Task<uint> SpawnStasisPod(Player player, CrucibleState state, (int X, int Y) at, (int X, int Y) boss,
        float facing, MonsterCatalog.Variety? variety)
    {
        uint id = player.TakeObjectId();
        string varietyId = variety?.Id ?? "?";
        // At scale 1 (the .ot sets no size), its centre raised to the middle of the body it holds, as in a retail clip where
        // the orbs float around their bosses, even past the platform's rim. The shader moves the body flat, so it is drawn
        // at the boss's own height: a fixed height (it replaces the client's terrain sample) of the ground under the boss
        // (else the platform's centre) plus the lift; the wire's positive direction is down. Turned as the boss is (the
        // rig's front, aux_line, is -Y). idle_stasis_midline.pet's inner sphere shows inside the shell, as in retail.
        float lift = HeldBossFit(variety).MiddleUp;
        float? height = (player.SurfaceSteps(boss.X, boss.Y) ?? player.SurfaceSteps(state.Center.X, state.Center.Y)) is int ground
            ? -(ground * 7.8125f + lift)
            : null;
        var pod = new QuestObject(at.X, at.Y, StasisPodComponents, Rotation: facing, Height: height, TransitionState: 1)
            { Awake = true };
        var blob = pod.Blob();
        // Not held for the birth (CreateForArena): nothing later waits on the pod, and a held create costs a client frame
        // per pod on a lockstep client while the entry holds the gate.
        bool sent = await CreateForArena(player, state, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(StasisPodType), blob),
            $"0x02bb MavenStasisPod 0x{id:x} at ({at.X}, {at.Y}) holding {varietyId}");
        return sent ? id : 0;
    }

    /// <summary>The worn armour a variety's MonsterArmours row adds (body armour, gloves, boots), whose skinned meshes draw
    /// as bright bars across a boss under the stasis look (0x1417c6a10); its weapons and helmet draw fine.</summary>
    static bool StasisBarredPiece(VisibleItem item) => item.Slot is 2 or 5 or 6;

    /// <summary>The held boss's stasis shader variables (its shape), off its record once it breaks out.</summary>
    static readonly uint[] StasisVariableHashes =
        [QuestObject.VariableHash("stasis_orb_offset"), QuestObject.VariableHash("stasis_monster_scale")];

    /// <summary>A held boss's gear: all of it but the pieces the stasis look draws as bars.</summary>
    static IReadOnlyList<VisibleItem>? HeldGear(IReadOnlyList<VisibleItem>? gear) =>
        gear is null ? null : [.. gear.Where(item => !StasisBarredPiece(item))];

    /// <summary>The stasis_monster_scale that draws a held boss at its fitted size whatever size its mods give it
    /// (actor_scale_+%), so it never outgrows HeldBossFit's middle and reach; at most 1.</summary>
    static float HeldBossStasisScale(MonsterCatalog.Variety? variety, int modScalePct) =>
        Math.Clamp(HeldBossFit(variety).Fit * 100 / Math.Max(1, 100 + modScalePct), 0.01f, 1);

    /// <summary>A boss's fit inside an orb, from its own model as the client files give it: the BoundingBox of each mesh
    /// its .ao skins (or the .ao it extends), times the variety's ModelSizeMultiplier. Fit is the factor that brings its
    /// largest extent inside HeldBossFillOfOrb of the orb's width (1 when it fits); MiddleUp is how far above its feet
    /// the middle of the fitted model is; Reach is how far the fitted model reaches from its origin along its front-back
    /// axis, the farther way (the stasis fade runs along it). Read once per variety.</summary>
    static (float Fit, float MiddleUp, float Reach) HeldBossFit(MonsterCatalog.Variety? variety)
    {
        // Without a model: the middle at the orb's, the body as deep as the widest it may be.
        (float, float, float) unknown = (1, StasisPodRadiusWorld, StasisPodRadiusWorld * HeldBossFillOfOrb);
        if (variety?.AnimatedObject is not { Length: > 0 } ao) return unknown;
        double modelScale = variety.ModelScale;
        if (!(modelScale > 0) || !double.IsFinite(modelScale)) return unknown;
        return HeldBossFits.GetOrAdd(variety.Id, _ =>
        {
            // .sm BoundingBox: x/y/z minimum then maximum, z negative up. Worked in double, so no sum or product of
            // file values overflows on the way.
            double[]? box = null;
            foreach (string mesh in AnimatedObjectSkins(ao))
            {
                if (ReadClientText(mesh) is not { } text) continue;
                var m = Regex.Match(text, @"BoundingBox\s+(\S+)\s+(\S+)\s+(\S+)\s+(\S+)\s+(\S+)\s+(\S+)");
                if (!m.Success) continue;
                var b = new double[6];
                bool ok = true;
                for (int i = 0; i < 6; i++)
                    ok &= double.TryParse(m.Groups[i + 1].Value, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out b[i]) && double.IsFinite(b[i]);
                if (!ok) continue;
                if (box is null) box = b;
                else
                    for (int i = 0; i < 3; i++) { box[i] = Math.Min(box[i], b[i]); box[i + 3] = Math.Max(box[i + 3], b[i + 3]); }
            }
            if (box is null) return unknown;
            double extent = Math.Max(box[3] - box[0], Math.Max(box[4] - box[1], box[5] - box[2])) * modelScale;
            if (!(extent > 0)) return unknown;
            double fit = Math.Min(1, 2.0 * StasisPodRadiusWorld * HeldBossFillOfOrb / extent);
            double middleUp = -(box[2] + box[5]) / 2 * modelScale * fit;
            double reach = Math.Max(0, Math.Max(-box[1], box[4])) * modelScale * fit;
            // A box no model has (not a number, without size, or lying far from its own origin) is no measure: the
            // middle goes to the client as the orb's height and the reach decides how far out the boss stands.
            if (!((float)fit > 0) || !(Math.Abs(middleUp) <= HeldBossFitLimitWorld) || !(reach <= HeldBossFitLimitWorld))
                return unknown;
            return ((float)fit, (float)middleUp, (float)reach);
        });
    }

    /// <summary>The meshes an .ao draws: its <c>skin</c> lines, or those of the .ao it extends when it has none.</summary>
    static List<string> AnimatedObjectSkins(string ao)
    {
        for (int depth = 0; depth < 8 && ReadClientText(ao.EndsWith(".ao", StringComparison.OrdinalIgnoreCase) ? ao : ao + ".ao")
                 is { } text; depth++)
        {
            var skins = Regex.Matches(text, @"(?m)^\s*skin\s*=\s*""([^""]+)""").Select(m => m.Groups[1].Value).ToList();
            if (skins.Count > 0) return skins;
            var parent = Regex.Match(text, @"extends\s+""([^""]+)""");
            if (!parent.Success || parent.Groups[1].Value.Equals("Metadata/Parent", StringComparison.OrdinalIgnoreCase)) break;
            ao = parent.Groups[1].Value;
        }
        return [];
    }

    /// <summary>A client text file from the game pack, or null when the pack is missing, does not hold its type or can't
    /// be read (a boss whose files can't be read gets the default fit).</summary>
    static string? ReadClientText(string path)
    {
        if (!GameServer.Data.Ggpk.GamePack.Covers(path) || !File.Exists(GameServer.Data.Ggpk.GamePack.DefaultFile)) return null;
        try
        {
            return GameServer.Data.Ggpk.GamePack.Default.TryRead(path) is { } data
                ? GameServer.Data.Terrain.TerrainText.Decode(data) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[maven] Crucible could not read {path} from the game pack: {ex.Message}");
            return null;
        }
    }

    /// <summary>Gives each boss whose emerge has ended its own entrance grace back, wherever the area keeps it (a dormant
    /// boss too); only a boss gone from both is dropped without it. Under the state's gate.</summary>
    static void EndCrucibleEmerges(GameArea area, CrucibleState state, double now)
    {
        for (int i = state.Emerging.Count - 1; i >= 0; i--)
        {
            var (id, grace, ends) = state.Emerging[i];
            if (ends > now) continue;
            if (FindCrucibleBoss(area, id, out var boss)) EndEmergeGrace(boss, grace);
            state.Emerging.RemoveAt(i);
        }
    }

    /// <summary>Puts back the grace the boss had before its break-out, unless the grace has been turned off since: a
    /// change to false stays.</summary>
    static void EndEmergeGrace(SpawnedMonster boss, bool grace)
    {
        if (boss.EntranceGrace) boss.EntranceGrace = grace;
    }

    /// <summary>What asks for a break-out: the click on the centre, a kill, or the hub tick.</summary>
    enum CrucibleRelease { Click, Kill, Tick }

    /// <summary>Breaks bosses picked at random (the arena's own random) out of their pods. Decided under one hold of the
    /// gate from the state and the arena's living bosses, so two callers at once never fill the same gap: the opening
    /// still owed (any caller pays it: every waiting boss with <see cref="CrucibleState.ReleaseAll"/>, else as many as
    /// bring the living up to 3), else up to 3 living (a kill, or the tick's count), else one when the timer is due (the
    /// tick). The pod fades out, the boss shows the emerge effect and fights once it is out, and a spawnDirection line
    /// runs from its orb to it. Every break-out starts the timer over from the arena's clock; with nobody in the arena
    /// nothing changes and whatever is due stays due. With <paramref name="skipIfBusy"/> (the tick) a taken gate means
    /// "next tick".</summary>
    static async Task<int> ReleaseNextCrucibleBosses(Player player, CrucibleState state, CrucibleRelease reason,
        bool skipIfBusy = false)
    {
        if (state.Completed || _unloaded) return 0;
        var picked = new List<string>();
        // Each break-out's sends, made once all of the server's state is set: a send that fails leaves no boss frozen,
        // uncounted or with a pod no one removes.
        var fades = new List<uint>();
        var dressings = new List<(uint Id, SpawnedMonster Boss, byte[] Equipment)>();
        var lines = new List<((int X, int Y) From, float Scale, float Rotation)>();
        bool used = false, opening = false, all = false;
        int stillStaged = 0;
        Player? live = null;
        if (skipIfBusy) { if (!state.Gate.Wait(0)) return 0; }
        else await state.Gate.WaitAsync();
        try
        {
            if (state.Completed || _unloaded || state.StagedBosses.Count == 0) return 0;
            // The caller may have left while this waited (the click's sends, a kill queued on the gate): the arena's own
            // area, clock and peers, through whoever still stands in it; nobody there, nothing changes.
            if ((live = CrucibleRunner(player, state)) is null) return 0;
            var area = live.Area;
            double now = global::Game.AreaTime(live);
            int living = state.BossIds.Count(id => CrucibleBossAlive(area, id));
            opening = state.OpeningPending;
            all = opening && state.ReleaseAll;
            int wanted = all ? state.StagedBosses.Count
                : opening || reason != CrucibleRelease.Click && living < CrucibleBossesOut ? CrucibleBossesOut - living
                : reason == CrucibleRelease.Tick && now >= state.NextReleaseAt ? 1
                : 0;
            var rng = global::Game.AreaRng(live);
            while (picked.Count < wanted && state.StagedBosses.Count > 0)
            {
                int slot = state.StagedBosses.Keys.ElementAt(rng.Next(state.StagedBosses.Count));
                var staged = state.StagedBosses[slot];
                // Looked up in the arena before the slot goes: a boss dead or gone from it is used up with its slot.
                var boss = FindCrucibleBoss(area, staged.Id, out var found) && CrucibleBossAlive(area, staged.Id) ? found : null;
                state.StagedBosses.Remove(slot);
                used = true;
                if (staged.Pod != 0)
                {
                    fades.Add(staged.Pod);
                    state.ReleaseEffects.Add(new(staged.Pod, state.Center, now + StasisPodFadeSeconds, StasisPodType));
                }
                if (boss is null) continue;
                // Out of harm until the emerge ends: the hub tick gives its own grace back then.
                boss.EntranceGrace = true;
                state.Emerging.Add((staged.Id, staged.Grace, now + StasisEmergeSeconds));
                boss.NonBlocking = false;
                boss.ScriptHeld = false;
                boss.NonTargetable = false;
                global::Game.SetStats(live, staged.Id, FreedBossStats);
                boss.BusyUntil = now + StasisEmergeSeconds;
                // Out of stasis (its client look goes with the buff), the emerge shown for the moment it takes on a
                // display buff that ends on its own.
                area.Buffs.Clear(staged.Id, AtlasBosses.MavenStasisBuffRow, staged.Id);
                if (BuffRows.Find(VisualDisplayBuff) is var display and not 0)
                    area.Buffs.Set(staged.Id, new(display, staged.Id,
                        U68: Buff.Seconds(StasisEmergeSeconds), Visual: StasisEmergeVisual));
                // The record later joiners, re-shows and wakes are sent: without the stasis variables, and with its
                // worn armour back, which an awake boss is also sent now (one asleep gets it when it wakes:
                // SharedMonsters' wake sends its record's equipment).
                if (live.Instance?.World.MonsterOrigins.TryGetValue(staged.Id, out var origin) == true)
                {
                    bool dress = boss.Variety?.Weapons is { } gear && gear.Any(StasisBarredPiece);
                    var freed = origin.Object with
                    {
                        Variables = [.. origin.Object.Variables.Where(v => !StasisVariableHashes.Contains(v.Hash))],
                        Equipped = dress ? boss.Variety!.Weapons : origin.Object.Equipped,
                    };
                    live.Instance.World.MonsterOrigins[staged.Id] = origin with { Object = freed };
                    if (dress && InstanceEntities.MonsterEquipmentUpdate(staged.Id, freed) is { } equipment)
                        dressings.Add((staged.Id, boss, equipment));
                }
                state.BossIds.Add(staged.Id);
                picked.Add($"{boss.Variety?.Id} 0x{staged.Id:x} slot {slot}");
                // It already stands in front of its orb, where its body is drawn back to: a spawnDirection streak runs
                // from the orb to it.
                var at = boss.Walk.Position(now);
                float dx = at.X - staged.Orb.X, dy = at.Y - staged.Orb.Y;
                float length = MathF.Sqrt(dx * dx + dy * dy);
                if (length > 0)
                    lines.Add((staged.Orb, length * WorldUnitsPerCell / SpawnDirectionLengthWorld, MathF.Atan2(dx, -dy)));
            }
            if (picked.Count > 0)
            {
                state.NextReleaseAt = now + CrucibleReleaseSeconds;
                // Paid only by bosses that really broke out: one found dead in its pod leaves it owed.
                if (opening) state.OpeningPending = false;
            }

            // Every send after an await goes through whoever stands in the arena at that moment, and each player's send
            // checks at its gate that they still stand there: a player who leaves mid-release gets nothing meant for it.
            foreach (uint pod in fades)
            {
                if (CrucibleRunner(live, state) is not { } runner) break;
                var fade = InstanceEntities.TransitionableUpdate(pod, StasisPodTransitionableIndex, 2);
                string log = $"0x02bc MavenStasisPod 0x{pod:x} transition 1->2 (fadeout)";
                await ForArenaPeers(runner, state, "break-out (pod fade)",
                    peer => SendRecordForArena(peer, state, pod, fade, log));
            }
            foreach (var (id, boss, equipment) in dressings)
            {
                if (CrucibleRunner(live, state) is not { } runner) break;
                string log = $"0x02bc monster 0x{id:x} equipment (out of stasis)";
                await ForArenaPeers(runner, state, "break-out (armour)",
                    peer => SendRecordForArena(peer, state, id, equipment, log, () => !boss.Asleep));
            }
            foreach (var (from, scale, rotation) in lines)
            {
                if (_unloaded || CrucibleRunner(live, state) is not { } runner) break;
                await SpawnReleaseLine(runner, state, now + SpawnDirectionSeconds, from, scale, rotation);
            }
        }
        finally
        {
            stillStaged = state.StagedBosses.Count;
            ReleaseCrucibleGate(state);
        }
        int spawnedCount = picked.Count;
        if (spawnedCount > 0)
            Console.WriteLine($"[maven] Crucible break-out ({(opening ? all ? "opening, all at once" : "opening" : reason.ToString().ToLowerInvariant())}): {string.Join(", ", picked)}; {stillStaged} still in pods");
        if (state.Retired) return spawnedCount;
        // The keystone or mod line plays on the release-all opening; every other break-out has her release line.
        if (spawnedCount > 0)
            foreach (var peer in ArenaPeers(live!, state))
            {
                if (!InArena(peer, state)()) continue;
                try { await PlayMavenDialog(peer, all ? "MavenKeystoneSummonBosses" : "MavenReleaseBossIntoArena"); }
                catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
                catch (Exception ex) { LogCruciblePeerFailure("release line", peer, ex); }
            }
        // Every waiting boss found dead or gone: nothing else would end the fight.
        if (used && spawnedCount == 0) await CompleteCrucibleIfCleared(live!, state, skipIfBusy);
        return spawnedCount;
    }

    /// <summary>A spawnDirection line from a freed boss's orb to where it stands, for every player in the arena; the hub tick removes it at
    /// <paramref name="ends"/>. Under the gate.</summary>
    static async Task SpawnReleaseLine(Player runner, CrucibleState state, double ends, (int X, int Y) from, float scale,
        float rotation)
    {
        uint id = runner.TakeObjectId();
        var line = new EffectObject(from.X, from.Y, CrucibleReleaseArt)
        {
            Scale = scale,
            Rotation = rotation,
            Flags0 = EffectObject.FixedRotation,
        };
        var blob = line.Blob();
        state.ReleaseEffects.Add(new(id, from, ends, CrucibleReleaseArt, scale));
        if (!await CreateForArena(runner, state, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob), null, wake: true))
            state.ReleaseEffects.RemoveAll(fx => fx.Id == id);
    }

    /// <summary>The invitation a <c>MavenHub</c> run stands: the map item's own, else the Atlas fight whose turn it is by
    /// the quest flags, ready or not.</summary>
    static MapBossFights.Invitation? InvitationFor(Player player, int itemRow) =>
        (itemRow > 0 ? MapBossFights.Current.InvitationOf(itemRow) : null)
        ?? ActiveAtlasFight(player.Character.LeagueQuestFlags);

    static byte CrucibleAreaLevel(MapBossFights.Invitation? fight) => (byte)Math.Clamp(fight?.AreaLevel ?? 73, 68, 85);

    /// <summary>Resolves the boss MonsterVarieties to spawn inside <c>MavenHub</c>: the bosses of the player's
    /// witnessed Atlas maps for <c>Atlas1..5</c> (only those witnessed, even if fewer than required), or the fight's
    /// <c>WitnessAreas</c> bosses for <c>Void1..6</c>.</summary>
    public static List<string> ResolveCrucibleBosses(Player player, MapBossFights.Invitation? fight)
    {
        var bosses = new List<string>();
        if (fight is { IsVoid: true })
        {
            foreach (string boss in MapBossFights.Current.CrucibleWitnesses(fight.ItemRow))
                bosses.Add(fight.Id == "Void5" && boss == VenariusBoss ? FearedVenariusCopy : ArenaCopyOf(boss));
            return bosses;
        }

        int usedMaps = 0;
        var data = WorldOf(PlayerOf(player)).AccountData;
        int need = Math.Max(1, fight?.Count ?? 3);
        foreach (ushort areaHash in WitnessOrder(data))
        {
            if (usedMaps >= need) break;
            if (AtlasProgress.FindByAreaHash16(areaHash) is not { IsWitnessable: true }) continue;
            if (!_worldAreasByHash.TryGetValue(areaHash, out var areaInfo) || areaInfo.FinalBosses.Count == 0) continue;
            usedMaps++;
            // Estimated (client text ClientStrings 5665: the Maven replicates the witnessed boss encounter in her
            // realm): every boss of the map's own fight, itself where it has no arena copy (Liantra beside Bazur in the
            // Tower).
            foreach (string boss in areaInfo.FinalBosses.Select(ArenaCopyOf))
                if (!bosses.Contains(boss, StringComparer.Ordinal))
                    bosses.Add(boss);
        }
        if (usedMaps < need)
            Console.WriteLine($"[maven] {fight?.Id ?? "Atlas"}: {usedMaps} witnessed map(s) for {need} needed; "
                + "the arena holds only those");
        return bosses;
    }

    static async Task CheckCrucibleCompletion(Player player, MonsterInfo monster)
    {
        if (!CrucibleStates.TryGetValue(player.Instance, out var state) || !state.Started || state.Completed)
            return;
        int livingBosses;
        bool pending;
        // BossIds and StagedBosses change under the gate (ReleaseNextCrucibleBosses); read and change them there too,
        // and release the gate before releasing more bosses or completing the fight, which take it again. The count reads
        // the arena's own area: the killer may have left while this waited.
        await state.Gate.WaitAsync();
        try
        {
            if (state.Completed || monster.ObjectId == 0) return;
            // Already taken off by the hub tick's count: its own break-out or completion never waits for the gate and
            // may have lost it to this hold, so this kill still runs the same recount and release-or-complete (both
            // recount under the gate, so running twice is harmless). Any other monster's death changes nothing here.
            if (!state.BossIds.Remove(monster.ObjectId) && !state.CountedDead.Remove(monster.ObjectId)) return;
            // The kill's own position wins over the count's, which guessed among the deaths it saw at once.
            state.LastDeathAt = (monster.X, monster.Y);
            var area = state.Instance.World.Area;
            livingBosses = state.BossIds.Count(id => CrucibleBossAlive(area, id));
            pending = state.StagedBosses.Count > 0;
        }
        finally { ReleaseCrucibleGate(state); }
        // Keep 3 out: a boss that dies with fewer than 3 left alive lets another break out at once. The release counts the
        // living again under its own hold of the gate: two kills at once, or a kill and the timer, fill one gap.
        if (pending && livingBosses < CrucibleBossesOut
            && await ReleaseNextCrucibleBosses(player, state, CrucibleRelease.Kill) > 0)
            return;
        if (livingBosses > 0) return;
        await CompleteCrucibleIfCleared(player, state);
    }

    // The fight an invitation's portals open, fixed when Kirac opens them: the arena stands these bosses however the
    // witnesses change afterwards. Kept in the map run (MapDevice.Run.ContentData), which outlives a reload of this
    // module; an invitation whose 6 portals are used is lost with its witnesses.
    const string PlannedFightKey = "maven.fight", PlannedBossesKey = "maven.bosses";

    /// <summary>The fight and bosses <see cref="PlanInvitation"/> fixed for a run, or null for a run it did not
    /// plan.</summary>
    static (MapBossFights.Invitation? Fight, List<string> Bosses)? PlannedFightOf(
        IReadOnlyDictionary<string, string>? data)
    {
        if (data is null || !data.TryGetValue(PlannedBossesKey, out string? bosses)) return null;
        var fight = data.GetValueOrDefault(PlannedFightKey) is { Length: > 0 } id
            ? MapBossFights.Current?.InvitationById(id) : null;
        return (fight, [.. bosses.Split(',', StringSplitOptions.RemoveEmptyEntries)]);
    }

    /// <summary>MapOpening: an invitation opens only while it is ready and its step is the current one, so a copy
    /// lifted out of the receptacle cannot open a second arena after the first used the witnesses up, nor an Atlas
    /// step already won; and only with a boss the server can build, so an arena that would not start keeps the
    /// invitation in the device. An opening let through carries its fight and bosses into the run.</summary>
    internal static void PlanInvitation(MapOpening request)
    {
        if (request.Opening is not { } opening || opening.Area.Id != MavenHubAreaId) return;
        var player = request.Player;
        var fight = InvitationFor(player, opening.ItemRow);
        var flags = player.Character.LeagueQuestFlags;
        if (!(fight is null ? flags.Contains(LqfAtlasReady) : InvitationOpenable(fight, flags)))
        {
            Console.WriteLine($"[maven] {player.Connection.Remote} opening {fight?.Id ?? "Atlas"}: "
                + "refused, the invitation is not ready");
            request.Opening = null;
            // Server text: the client's MapDeviceWarningNotEnoughCollectedMapsForMaven only covers too few witnesses.
            request.Reason = "This Maven invitation is not ready.";
            return;
        }
        var bosses = BuildableBosses(fight, ResolveCrucibleBosses(player, fight));
        if (bosses.Count == 0)
        {
            request.Opening = null;
            // Server text: no client string covers an arena the server cannot fill.
            request.Reason = "The Maven cannot stand any boss of this invitation yet.";
            return;
        }
        var data = opening.ContentData is null ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(opening.ContentData, StringComparer.Ordinal);
        data[PlannedFightKey] = fight?.Id ?? "";
        data[PlannedBossesKey] = string.Join(',', bosses);
        request.Opening = opening with { ContentData = data };
    }

    /// <summary>What Kirac's options ask (NPCTalk 2313-2323): the invitation's ready mark and the step before it. The
    /// five Atlas steps share one ready mark, and each hides once won, so an Atlas invitation must also be the current
    /// step (<see cref="ActiveAtlasFight"/>).</summary>
    static bool InvitationOpenable(MapBossFights.Invitation fight, IReadOnlySet<int> flags) =>
        (fight.ReadyLeagueFlag <= 0 || flags.Contains(fight.ReadyLeagueFlag))
        && (fight.PrereqLeagueFlag <= 0 || flags.Contains(fight.PrereqLeagueFlag))
        && (fight.IsVoid || ActiveAtlasFight(flags) == fight);

    /// <summary>Opening an invitation uses up its witnesses and its ready mark at once, in every invitation (The
    /// Feared's witnesses are its five fights; an Atlas invitation's are all the Atlas maps witnessed).</summary>
    internal static async Task ConsumeInvitationWitnesses(Player player, MapDevice.OpenMap map)
    {
        if (map.Area.Id != MavenHubAreaId || PlannedFightOf(map.ContentData) is not { } plan) return;
        if (player.ModuleWindow == InvitationWindow)
        {
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        var (fight, bosses) = plan;
        Console.WriteLine($"[maven] {player.Connection.Remote} opened {fight?.Id ?? "Atlas"}: "
            + $"arena bosses {string.Join(", ", bosses)}");
        var data = WorldOf(PlayerOf(player)).AccountData;
        if (fight is { IsVoid: true })
            RemoveWitnessedAreas(data, fight.WitnessAreaHashes);
        else
            RemoveWitnessedAreas(data,
                [.. WitnessedAreas(data).Where(h => AtlasProgress.FindByAreaHash16(h) is { IsWitnessable: true })]);
        int ready = fight?.ReadyLeagueFlag ?? LqfAtlasReady;
        if (ready > 0 && player.Character.LeagueQuestFlags.Contains(ready))
            await SetLeagueQuestFlags(player, [ready], on: false);
        await AtlasFeature.Refresh(player);
    }

    static async Task ApplyCrucibleBaseCompletion(Player peer)
    {
        // The witnesses and the ready mark went when the portals opened (ConsumeInvitationWitnesses).
        var lqfs = peer.Character.LeagueQuestFlags;
        // Advance base progression LQFs immediately; first-clear passive reward waits until beacon interaction (state 2 -> 3).
        var toSet = new List<int>();
        if (!lqfs.Contains(LqfCompletedAnyMavenFight)) toSet.Add(LqfCompletedAnyMavenFight);
        if (!lqfs.Contains(LqfMavenBossUnlocked)) toSet.Add(LqfMavenBossUnlocked);
        if (!lqfs.Contains(LqfVoidQuestUnlocked)) toSet.Add(LqfVoidQuestUnlocked);
        if (toSet.Count > 0)
            await SetLeagueQuestFlags(peer, toSet);
    }

    // The achievements' own text (Achievements rows 1735 and 1633): "while they have at least 5 Explicit Modifiers",
    // "while they have at least 70% item Quantity".
    const int InvitationAchievementExplicitMods = 5, InvitationAchievementQuantityPct = 70;

    /// <summary>The opened invitation's explicit mod count and item quantity, as its tooltip shows them: the run's
    /// <see cref="MapMods.ExplicitMods"/> are the invitation's own rolled explicits (MapDeviceRecipes "MavenFight"
    /// adds no mods of its own), unscaled. A fight opened without an invitation has neither.</summary>
    static (int ExplicitMods, int Quantity) InvitationRolls(MapMods mods)
    {
        int quantity = 0;
        foreach (var mod in mods.ExplicitMods)
            quantity += mod.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct)
                + mod.GetValueOrDefault(Stat.MapImplicitItemDropQuantityPlusPct)
                + mod.GetValueOrDefault(Stat.MapUnscaledItemDropQuantityPlusPct);
        return (mods.ExplicitMods.Count, quantity);
    }

    /// <summary>With <paramref name="skipIfBusy"/> (the hub tick, which must not wait) a taken gate means "look again at
    /// the next count": the fight stays uncompleted until then.</summary>
    internal static async Task CompleteCrucibleFight(Player player, CrucibleState state, (int X, int Y) dropAt,
        bool skipIfBusy = false)
    {
        // Two last bosses dying at once both reach here: only one completes the fight. It completes for whoever stands in
        // the arena then (the killer may have left meanwhile); with nobody there it waits for the hub tick of the next.
        Player? live;
        List<Player> peers;
        if (skipIfBusy) { if (!state.Gate.Wait(0)) return; }
        else await state.Gate.WaitAsync();
        try
        {
            if (state.Completed || _unloaded || (live = CrucibleRunner(player, state)) is null) return;
            // Reward is still RewardUndecided: nothing to claim until the completion below decides whether there is a
            // first-clear reward. Completed last: a save reads the rest only once it is set.
            state.LootAt = dropAt;
            state.OwedLoot = null;
            Volatile.Write(ref state.LootPutDown, 0);
            lock (state.LootUnshown) state.LootUnshown.Clear();
            state.LootOwed = true;
            state.Completed = true;
            SaveCrucible(state);
            // Who won it: the players in the arena as it completes, taken under the gate before any await.
            peers = InstancePeers(live).ToList();
        }
        finally { ReleaseCrucibleGate(state); }
        if (state.Retired) return;
        // Completed is set and the reward undecided; whatever below throws, the reward and the loot are not lost: an
        // unsettled reward falls back to claimable (the claim grants the first-clear reward only to a player still
        // missing its flag, so it can give nothing undue), and loot still owed waits for the next hub tick.
        bool rewardSettled = false, deviceSynced = false;
        player = live;
        try
        {
            var fight = state.Fight;
            var run = global::Game.MapRunOf(player);
            string? owner = run?.Owner;
            var (explicitMods, quantity) = InvitationRolls(run?.Mods ?? MapMods.None);
            bool ownerPresent = false;
            bool anyFirstClear = false;

            foreach (var peer in peers)
            {
                try
                {
                    string peerName = CharacterName(peer);
                    if (!string.IsNullOrEmpty(owner) && Saves.SaveNames.Equals(owner, peerName))
                        ownerPresent = true;
                    var lqfs = peer.Character.LeagueQuestFlags;
                    bool firstClear = fight is { CompleteLeagueFlag: > 0 } && !lqfs.Contains(fight.CompleteLeagueFlag);
                    anyFirstClear |= firstClear;

                    await ApplyCrucibleBaseCompletion(peer);
                    if (!string.IsNullOrEmpty(peerName)) lock (state.CompletedPeers) state.CompletedPeers.Add(peerName);
                    if (fight is not null && _invitationAchievements.TryGetValue(fight.Id, out var achievements))
                    {
                        if (quantity >= InvitationAchievementQuantityPct)
                            foreach (string id in achievements.Won) await global::Game.AwardAchievementItem(peer, id);
                        if (explicitMods >= InvitationAchievementExplicitMods)
                            foreach (string id in achievements.Counted)
                                await global::Game.AdvanceAchievementCounter(peer, id);
                    }
                }
                catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
                catch (Exception ex) { LogCruciblePeerFailure("completion (base progress)", peer, ex); }
            }
            if (fight is { CompleteLeagueFlag: > 0 } && !string.IsNullOrEmpty(owner) && !ownerPresent)
                anyFirstClear = true;

            Interlocked.CompareExchange(ref state.Reward, anyFirstClear ? RewardClaimable : RewardNone, RewardUndecided);
            rewardSettled = true;
            SaveCrucible(state);

            // The device follows the settled claim, for whoever stands in the arena now (a player who entered during
            // the work above included); a throw before this leaves it to the finally below.
            await SyncCrucibleDevice(player, state, "completed", skipIfBusy);
            deviceSynced = true;

            // The winners keep their Atlas refresh wherever they stand; a player who entered meanwhile is in the arena's
            // list now. The arena's flags and Maven's lines go only to a player still in the arena at that send.
            foreach (var peer in peers.Union(ArenaPeers(player, state)))
            {
                try
                {
                    if (InArena(peer, state)()) await FlushQuestFlags(peer, "Maven Crucible complete");
                    await AtlasFeature.SyncTreeFlags(peer);
                    await AtlasFeature.Refresh(peer);
                    if (!InArena(peer, state)()) continue;
                    // Estimated from the lines' words (MavenDialog names no trigger): "We've won! The Atlas is ours." only
                    // ends The Atlas (Atlas5); every other arena ends on her outro, then her prompt to bring more
                    // ("Go get more." .. "Now go retrieve more challengers for the next round!").
                    if (fight?.Id == "Atlas5") await PlayMavenDialog(peer, "MavenAllBossesDead");
                    else
                    {
                        await PlayMavenDialog(peer, "MavenOutroMultiBossArena");
                        await PlayMavenDialog(peer, "MavenPostfightPrompt");
                    }
                }
                catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
                catch (Exception ex) { LogCruciblePeerFailure("completion (flags and lines)", peer, ex); }
            }

            await DropCrucibleLoot(player, state, skipIfBusy);
        }
        finally
        {
            if (!rewardSettled)
            {
                Interlocked.CompareExchange(ref state.Reward, RewardClaimable, RewardUndecided);
                SaveCrucible(state);
            }
            if (state.LootOwed && !state.Retired) state.LootWaiting = true;
            // The completion broke off before the device heard of it: it still shows the fight (state 1, not usable)
            // while the server holds the reward claimable, so bring it in line now.
            if (!deviceSynced)
            {
                try { await SyncCrucibleDevice(player, state, "completion broke off", skipIfBusy); }
                catch (Exception ex) { Console.WriteLine($"[maven] Crucible device sync after a failed completion failed: {ex}"); }
            }
        }
    }

    /// <summary>Drops the completion's loot once (<see cref="CrucibleState.LootOwed"/>): the Crescent Splinters and, in
    /// Void3, the Cortex. The completion work awaits peer sends and the Maven's lines, so the player it started through
    /// may have left by now: the drop goes into the arena's own instance, through whoever stands in it at that moment;
    /// with nobody there the loot stays owed and the hub tick of the next player drops it. Everything that decides what
    /// lands in the arena (the loot rule, the rolls, the arena's random, the snapped position) is read under the gate from
    /// a player standing in it, before any await; showing the items comes after (<see cref="ShowCrucibleLoot"/>), and
    /// a call with nothing owed only shows what is not shown yet. With <paramref name="skipIfBusy"/> (the tick) a taken
    /// gate means "next tick".</summary>
    static async Task DropCrucibleLoot(Player preferred, CrucibleState state, bool skipIfBusy = false)
    {
        Player? runner;
        Exception? failure = null;
        // A taken gate leaves the loot to the next tick, which drops only what is marked waiting.
        if (skipIfBusy) { if (!state.Gate.Wait(0)) { state.LootWaiting = true; return; } }
        else await state.Gate.WaitAsync();
        try
        {
            if (state.Retired || _unloaded) return;
            bool unshown;
            lock (state.LootUnshown) unshown = state.LootUnshown.Count > 0;
            // Nothing owed and nothing to show (dropped and shown by another hold): no tick need look again.
            if (!state.LootOwed && !unshown) { state.LootWaiting = false; return; }
            // Nobody there: the hub tick of whoever enters next drops it (LootWaiting, so the tick never drops it
            // ahead of a completion still playing its lines).
            if ((runner = CrucibleRunner(preferred, state)) is null) { state.LootWaiting = true; return; }
            if (state.LootOwed) failure = PutDownCrucibleLoot(runner, state);
        }
        finally { ReleaseCrucibleGate(state); }
        await ShowCrucibleLoot(runner, state);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>Puts the owed loot on the arena's ground, under the gate and without an await. Returns what stopped it
    /// short, if anything: the rest stays owed for the hub tick, and what reached the ground is shown all the same.</summary>
    static Exception? PutDownCrucibleLoot(Player runner, CrucibleState state)
    {
        var arena = state.Instance;
        try
        {
            // Rolled once: a roll that throws leaves the loot owed (the completion's finally, or the tick, tries again),
            // and a retry after a failed put-down places what is left of the same rolls.
            var items = state.OwedLoot;
            if (items is null)
            {
                items = RollCrucibleLoot(runner, state, state.LootAt);
                // Items down and no list: the list went with a reload (RestoreCrucible). This roll stands in for it,
                // less as many items as already lie on the ground.
                items.RemoveRange(0, Math.Min(Volatile.Read(ref state.LootPutDown), items.Count));
                state.OwedLoot = items;
            }
            try
            {
                // Each item leaves the owed list as it reaches the ground: one already there never drops twice.
                while (items.Count > 0)
                {
                    var (ground, log) = items[0];
                    uint id = arena.Ground.Add(ground, runner);
                    items.RemoveAt(0);
                    Interlocked.Increment(ref state.LootPutDown);
                    // 0: taken on the way down (GameEvents.ClaimGroundItem), nothing lies there to show.
                    if (id != 0) lock (state.LootUnshown) state.LootUnshown.Add((id, log));
                }
                state.OwedLoot = null;
                state.LootOwed = false;
                return null;
            }
            catch (Exception ex) { return ex; }
            finally
            {
                // Waiting until the tick has seen every item in the area's records (ShowCrucibleLoot), and not before
                // the caller has shown them itself.
                Volatile.Write(ref state.LootRetryAt, CrucibleRetryTime(runner, state));
                state.LootWaiting = true;
                SaveCrucible(state);
            }
        }
        catch (Exception ex) { return ex; }
    }

    /// <summary>Shows the loot that lies on the arena's ground and is not in the area's records yet, the way every
    /// other drop is shown (<c>Game.PresentDrops</c>): one create that the area keeps and gives to each player there
    /// and to each who enters later, whoever it went through. A create sent to each player on their own would leave
    /// the records with the last one's alone. An item leaves <see cref="CrucibleState.LootUnshown"/> only once the
    /// records hold it or it is gone from the ground (picked up), so one whose player left on the way, or whose
    /// module was reloaded, is shown by a later hub tick: an item on the ground and not in the records reaches
    /// nobody, not even a player who enters afterwards.</summary>
    static async Task ShowCrucibleLoot(Player preferred, CrucibleState state)
    {
        // An unloaded module shows nothing more: the next load takes these items up from the saved state.
        if (_unloaded || state.Retired) return;
        // One pass at a time; the tick comes back for whatever this one leaves.
        if (Interlocked.CompareExchange(ref state.LootShowing, 1, 0) != 0) { state.LootWaiting = true; return; }
        try
        {
            List<(uint Id, string Log)> pending;
            lock (state.LootUnshown) pending = [.. state.LootUnshown];
            if (pending.Count == 0) { LootSettled(state); return; }
            // Nobody there: the hub tick of whoever enters next shows them.
            if (CrucibleRunner(preferred, state) is not { } viewer) { state.LootWaiting = true; return; }
            var ground = state.Instance.Ground;
            var drops = new List<(uint Id, WorldItemObject Item, string Log)>();
            foreach (var (id, log) in pending)
                if (ground.Get(id) is { } item && !viewer.Area.Objects.Has(id)) drops.Add((id, item, log));
            if (drops.Count != pending.Count)
            {
                // Only what this pass looked at: an item put down meanwhile stays for the next.
                lock (state.LootUnshown)
                    state.LootUnshown.RemoveAll(e => pending.Exists(p => p.Id == e.Id) && !drops.Exists(d => d.Id == e.Id));
                SaveCrucible(state);
            }
            if (drops.Count == 0) { LootSettled(state); return; }
            // The records take a create in the area's frame: the tick looks again a second on, and by then finds these
            // there (nothing more to do) or shows them once more.
            Volatile.Write(ref state.LootRetryAt, CrucibleRetryTime(viewer, state));
            state.LootWaiting = true;
            // A connection that ended under the send: PresentDrops has given the rest to the area before it throws, or
            // they stay in LootUnshown for the tick.
            try { await global::Game.PresentDrops(viewer, drops); }
            catch (Exception ex) when (IsOutputFailure(viewer, ex)) { }
        }
        finally { Volatile.Write(ref state.LootShowing, 0); }
    }

    /// <summary>No tick need look at the loot again once nothing is owed and nothing waits to be shown. Read with the
    /// list held: an item put down under a show pass keeps the tick looking.</summary>
    static void LootSettled(CrucibleState state)
    {
        lock (state.LootUnshown)
            if (state.LootUnshown.Count == 0 && !state.LootOwed) state.LootWaiting = false;
    }

    /// <summary>What the completion drops at <paramref name="at"/>, rolled from <paramref name="runner"/>, a player standing
    /// in the arena: the Crescent Splinters, in stacks, and Void3's Cortex. No await and no write to the ground: the
    /// caller holds the gate and puts them down. Empty where the league's rules allow no loot.</summary>
    static List<(WorldItemObject Ground, string Log)> RollCrucibleLoot(Player runner, CrucibleState state, (int X, int Y) at)
    {
        var items = new List<(WorldItemObject, string)>();
        if (!GameEvents.AllowsLoot(runner)) return items;
        var fight = state.Fight;
        var rng = AreaRng(runner);
        var pos = runner.Layout.Near(at);
        if (ItemsFor(runner).Find(CrescentSplinterId) is { Supported: true } type)
        {
            int baseCount = fight?.Id switch
            {
                "Void5" => (int)CrescentVoid5.Value + rng.Next(2),
                "Void1" or "Void2" or "Void3" or "Void4" or "Void6" => (int)CrescentVoid.Value + rng.Next(2),
                "Atlas5" => (ushort)CrescentAtlas5.Value,
                _ => (ushort)CrescentOther.Value,
            };
            double iiq = global::Game.MapModsOf(runner)?.QuantityFactor ?? 1.0;
            double scaled = baseCount * Math.Max(0.5, iiq) * LeagueFor(runner).Rules.ItemDropMultiplier;
            int whole = (int)Math.Floor(scaled) + (rng.NextDouble() < scaled - Math.Floor(scaled) ? 1 : 0);
            int maxStack = Math.Max(1, (int)type.MaxStack);
            for (int left = Math.Max(1, whole); left > 0; left -= maxStack)
            {
                var item = ItemCatalog.Create(type) with { StackSize = (ushort)Math.Min(left, maxStack) };
                items.Add((new WorldItemObject(pos.X, pos.Y, item), $"Maven Crucible drops {item.StackSize}× Crescent Splinter"));
            }
        }
        if (fight?.Id == "Void3" && global::Game.RollCortexReward(runner, state.AreaLevel, rng) is { } cortex)
            items.Add((new WorldItemObject(pos.X, pos.Y, cortex.Item), "The Forgotten drops Cortex"));
        return items;
    }

    internal static async Task ClaimCrucibleReward(Player player, CrucibleState state)
    {
        // The claim and the device's new state together under the gate: a retirement clears the device there.
        List<Player> peers;
        await state.Gate.WaitAsync();
        try
        {
            if (!state.Completed || state.RewardClaimed || state.Retired || _unloaded) return;
            // Nobody left in the arena while this waited: the reward stays claimable for the next click.
            if (CrucibleRunner(player, state) is not { } runner) return;
            if (Interlocked.CompareExchange(ref state.Reward, RewardNone, RewardClaimable) != RewardClaimable) return;
            SaveCrucible(state);
            // Who shares the claim: the players in the arena as it is claimed, taken before any await.
            peers = InstancePeers(runner).ToList();
            // A device send that fails leaves the device to the hub tick's catch-up; the reward below is paid anyway.
            try { await SendCrucibleDeviceState(runner, state, "reward claimed"); }
            catch (Exception ex) when (IsOutputFailure(runner, ex)) { state.DeviceSyncWaiting = true; }
            catch (Exception ex)
            {
                state.DeviceSyncWaiting = true;
                Console.WriteLine($"[maven] Crucible device send on the reward claim failed: {ex}");
            }
        }
        finally { ReleaseCrucibleGate(state); }
        var fight = state.Fight;

        foreach (var peer in peers)
        {
            try
            {
                string peerName = CharacterName(peer);
                bool firstSeen;
                lock (state.CompletedPeers) firstSeen = string.IsNullOrEmpty(peerName) || state.CompletedPeers.Add(peerName);
                if (firstSeen) await ApplyCrucibleBaseCompletion(peer);

                var lqfs = peer.Character.LeagueQuestFlags;
                bool firstClear = fight is { CompleteLeagueFlag: > 0 } && !lqfs.Contains(fight.CompleteLeagueFlag);
                if (firstClear)
                {
                    // The flag is saved before it is sent. A send that fails leaves it set, and with it nothing
                    // grants the points again: they go with the flag, not with the send.
                    try { await SetLeagueQuestFlags(peer, [fight!.CompleteLeagueFlag]); }
                    finally
                    {
                        if (peer.Character.LeagueQuestFlags.Contains(fight!.CompleteLeagueFlag))
                        {
                            // The read and the write are one saved step, so a grant made in between is not lost.
                            Saves.Atomically(() => global::Game.SetAtlasRespecPoints(peer,
                                (ushort)Math.Min(ushort.MaxValue, global::Game.AtlasRespecPoints(peer) + 2)));
                            // Told here, so a flag send that failed does not leave the client without its points.
                            try { await AtlasModule.SyncAtlasPassivePoints(peer, $"Maven Crucible {fight.Id} claimed"); }
                            catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
                        }
                    }
                }
                // The reward is the character's wherever it stands; the arena's flags and Maven's line only in the arena.
                if (InArena(peer, state)()) await FlushQuestFlags(peer, "Maven Crucible reward claimed");
                await AtlasFeature.SyncTreeFlags(peer);
                await AtlasFeature.Refresh(peer);
                if (firstClear && InArena(peer, state)())
                    await PlayMavenDialog(peer, "MavenPassivesWon");
            }
            catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
            catch (Exception ex) { LogCruciblePeerFailure("reward claim", peer, ex); }
        }
    }

    static readonly LootConstant CrescentVoid5 = new("maven.crescent_splinters.void5", 6),
        CrescentVoid = new("maven.crescent_splinters.void_other", 3),
        CrescentAtlas5 = new("maven.crescent_splinters.atlas5", 3),
        CrescentOther = new("maven.crescent_splinters.other", 2);

    // ---- MavenBoss ("The Maven's Game", Ruleset 112) -----------------------------------------------------------------

    static ushort? fightEnvironment;
    static readonly RuleTable<InstanceState, RingMotion> Rings = new();

    // Count stepped frames. The world's stopwatch can advance while nobody is in the instance.
    sealed class RingMotion(long frame)
    {
        const double Rate = Math.PI / 16;
        const double Ramp = 5;
        long since = frame;
        double angle, speed;
        bool spinning;
        double Elapsed(long current) => Math.Max(0, current - since) * (FrameMs / 1000d);

        public bool Turn(long current, bool on)
        {
            if (spinning == on) return false;
            (angle, speed) = At(Elapsed(current));
            since = current;
            spinning = on;
            return true;
        }

        (double Angle, double Speed) At(double seconds)
        {
            double end = spinning ? Rate : 0;
            double t = Math.Min(seconds, Ramp);
            double v = speed + (end - speed) * t / Ramp;
            return ((angle + (speed + v) * t / 2 + (seconds - t) * end) % Math.Tau, v);
        }

        public byte[] Snapshot(long current)
        {
            double elapsed = Elapsed(current);
            double end = spinning ? Rate : 0;
            if (speed == end)
                return MavenBossRingStatePacket((byte)(spinning ? 1 : 0), (float)angle, (float)speed, 0, (float)elapsed);
            if (elapsed >= Ramp)
                return MavenBossRingStatePacket((byte)(spinning ? 1 : 0), (float)At(Ramp).Angle, (float)end, 0, (float)(elapsed - Ramp));

            // A join in a five-second transition: solve the constant angular speed whose line hits both the
            // exact unwrapped current angle at t=elapsed and final angle at t=Ramp (client switches at t=5, 141731710).
            var (_, velocity) = At(elapsed);
            double currentAngle = angle + (speed + velocity) * elapsed / 2;
            double finalAngle = angle + (speed + end) * Ramp / 2;
            double w = (finalAngle - currentAngle) / (Ramp - elapsed);
            double theta0 = (currentAngle - w * elapsed) % Math.Tau;
            return MavenBossRingStatePacket((byte)(spinning ? 2 : 3), (float)theta0, (float)w, 0, (float)elapsed);
        }
    }

    static RingMotion Motion(Player player) => Rings.GetValue(player.Instance, _ => new(player.Area.Frame));

    static async Task EnterMavenBoss(Player player)
    {
        if (!ClientHasQuestFlag(player, "SeenMavenBoss"))
            await SetQuestFlags(player, ["SeenMavenBoss"]);
        await Send(player, Motion(player).Snapshot(player.Area.Frame), "0x02c9 MavenBossFightRules ring motion");
        if (fightEnvironment is ushort row)
        {
            AreaEnvironments.EnsureState(player, MavenBossAreaId, (row, 2f));
            await AreaEnvironments.Sync(player, "0x00df MavenBossFight");
        }
    }

    /// <summary>Handles kills inside <c>MavenHub</c>, <c>MavenBoss</c>, off-Atlas <c>Void1..6</c> boss areas and maps
    /// with a Conqueror's citadel.</summary>
    internal static async Task OnMonsterKilled(Player player, MonsterInfo monster)
    {
        if (player.Layout.Id == MavenHubAreaId)
        {
            await CheckCrucibleCompletion(player, monster);
            return;
        }

        if (player.Layout.Id == MavenBossAreaId)
        {
            if (monster.VarietyId == MavenBossVariety && Motion(player).Turn(player.Area.Frame, true))
            {
                foreach (var peer in InstancePeers(player))
                {
                    await Send(peer, RulesetEventPacket(0, "maven_boss_start_rings"),
                        "0x001e MavenBossFightRules maven_boss_start_rings");
                    await Send(peer, MavenBossStartRingsPacket(),
                        "0x02c9 MavenBossFightRules (112) sub-id 2 start rings");
                }
            }
            else if (monster.VarietyId == MavenBrainBossVariety)
            {
                Motion(player).Turn(player.Area.Frame, false);
                foreach (var peer in InstancePeers(player))
                {
                    await Send(peer, RulesetEventPacket(0, "maven_boss_stop_rings"),
                        "0x001e MavenBossFightRules maven_boss_stop_rings");
                    await Send(peer, MavenBossStopRingsPacket(),
                        "0x02c9 MavenBossFightRules (112) sub-id 1 stop rings");
                    if (!peer.Character.LeagueQuestFlags.Contains(LqfMavenVoidstoneUnlocked))
                        await SetLeagueQuestFlags(peer, [LqfMavenVoidstoneUnlocked]);
                }
            }
            return;
        }

        // Off-Atlas Void1..6 witnessable areas (e.g. Shaper, Elder, Uber Atziri, Chayula, Guardians) have no AtlasNode
        // handled by AtlasModule.CompleteMapOnBossKill — record their Maven witness here when their final boss dies.
        // A citadel's Conqueror dies after his map is complete, so he is recorded here too.
        if (WatchesConqueror(player, monster.VarietyId)
            || IsVoidWitnessArea(player.Layout.Hash) && AtlasProgress.OfArea(player.Layout.Id) is null
                && IsAreaFinalBossKill(player, monster))
        {
            foreach (var peer in InstancePeers(player))
            {
                if (await OnMapBossKilled(player, peer, monster, null))
                    await AtlasFeature.Refresh(peer);
            }
        }
    }

    /// <summary>Every player in the Crucible is dead while bosses are still up.</summary>
    const double WipeAnnounceWindowSeconds = 5.0;

    internal static async Task OnPlayerDied(Player player)
    {
        if (player.Layout.Id != MavenHubAreaId || player.Instance is null
            || !CrucibleStates.TryGetValue(player.Instance, out var state) || !state.Started || state.Completed)
            return;
        var peers = InstancePeers(player);
        if (peers.Any(p => p.PlayerLife > 0)) return;
        double now = AreaTime(player);
        lock (state)
        {
            // One wipe, one line: nobody revives and dies again within this window.
            if (now - state.WipeAnnouncedAt < WipeAnnounceWindowSeconds) return;
            state.WipeAnnouncedAt = now;
        }
        // One peer's lost connection must not keep the line from the others: the window above blocks a retry.
        foreach (var peer in peers)
        {
            if (peer.Closed || peer.LeavingArea) continue;
            try { await PlayMavenDialog(peer, "MavenAllPlayersDead"); }
            catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
            catch (Exception ex) { LogCruciblePeerFailure("wipe line", peer, ex); }
        }
    }

    // 0x1407af500 tests the Writ (0x99d41959) against Player +0x1d0 bit 0x432 before Activate.
    // MavenBossQuest drives the quest tracker separately. The area's EndGameAvailable still comes from Kitava.
    internal static Task SyncWritAccess(Player player)
    {
        var flags = player.Character.LeagueQuestFlags;
        bool quest = flags.Contains(LqfMavenWritUnlocked);
        bool unlocked = flags.Contains(LqfMavenBossUnlocked);
        if (quest && unlocked) return Task.CompletedTask;

        bool startQuest = !quest && (player.Layout.Id == MavenBossAreaId
            || ItemsFor(player).Find(MavenWritId) is { } writ && ItemsOf(player).AnyOwnedItem(i => i.TypeHash == writ.Hash));
        if (startQuest)
            return SetLeagueQuestFlags(player, unlocked ? [LqfMavenWritUnlocked] : [LqfMavenBossUnlocked, LqfMavenWritUnlocked]);

        // Older accounts may have already used the Writ or claimed an invitation reward.
        if (!unlocked && (quest || flags.Contains(LqfCompletedAnyMavenFight)
            || flags.Contains(LqfMavenVoidstoneUnlocked) || AtlasFeature.HasCompletedInvitation(flags)))
            return SetLeagueQuestFlags(player, [LqfMavenBossUnlocked]);
        return Task.CompletedTask;
    }

    internal static Task OnMessagesHandled(Player player, IReadOnlyList<ushort> opcodes) =>
        opcodes.Any(id => id == InstanceMapDevice.MoveId || QuestItems.MovesItems(id))
            ? SyncWritAccess(player) : Task.CompletedTask;

    static bool IsAreaFinalBossKill(Player player, MonsterInfo monster)
    {
        if (!_worldAreasByHash.TryGetValue(player.Layout.Hash, out var info) || info.FinalBosses.Count == 0)
            return false;
        if (!info.FinalBosses.Contains(monster.VarietyId, StringComparer.Ordinal))
            return false;
        foreach (var m in player.Area.Monsters.Values)
        {
            if (m.Dead || m.Life <= 0) continue;
            if (monster.ObjectId != 0 && m.ObjectId == monster.ObjectId) continue;
            if (m.Variety is { Id.Length: > 0 } v && info.FinalBosses.Contains(v.Id, StringComparer.Ordinal))
                return false;
        }
        return true;
    }

    /// <summary>The arena's "boss" room points in world cells, in order around the centre (so one index is one spot on
    /// every entry). Empty when the level has none.</summary>
    static List<(int X, int Y)> CrucibleBossSpots(Player player, (int X, int Y) center) =>
        (player.Layout.Level?.Records ?? []).SelectMany(record => record.Rooms).Distinct()
            .SelectMany(room => room.Room.Points.Where(point => point.Name == CrucibleBossPoint)
                .Select(point => GameServer.Data.Terrain.Generation.AreaObjects.Place(room, point.X, point.Y, point.Angle)))
            .Select(at => (at.X, at.Y)).Distinct()
            .OrderBy(at => Math.Atan2(at.Y - center.Y, at.X - center.X)).ToList();

    static (int X, int Y) FindCrucibleCenter(Player player)
    {
        if (player.Layout.Level?.RoomObjects is { Count: > 0 } rooms)
        {
            var found = rooms.FirstOrDefault(o =>
                o.Type.Contains("MavenBossRush", StringComparison.OrdinalIgnoreCase)
                || o.Type.Contains("CentrePiece", StringComparison.OrdinalIgnoreCase));
            if (found is not null) return (found.X, found.Y);
        }
        return player.Layout.Near((player.Layout.SpawnX + 12, player.Layout.SpawnY));
    }

    static Task FlushQuestFlags(Player player, string reason) =>
        player.Connection.PlayerSent
            ? global::Game.SendWorldRecord(player, player.Id,
                InstanceEntities.PlayerQuestFlagsUpdate(player.Id, global::Game.PlayerQuestFlags(player)),
                $"0x02bc {reason}")
            : Task.CompletedTask;

    static IEnumerable<Player> InstancePeers(Player player)
    {
        var peers = InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance)
            && c.Connection.PlayerSent && !c.LeavingArea && !c.Closed).ToList();
        return peers.Contains(player) ? peers : [player, .. peers];
    }
}
