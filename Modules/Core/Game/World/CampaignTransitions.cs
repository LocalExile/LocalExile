using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;

/// <summary>
/// Scripted Transitionable states of campaign area transitions (Definition 8 §2–5): SouthBeachTownEntrance's three-state
/// gate, AscentTransition/MineEntranceTransition/RaptureTransition/CoreTransition/PortalDeviceTransition opened by their
/// quest flags, the Colosseum/Kaom map-marker gates, and the Slave Pens climb. The state lives in the player's layout
/// transition (<see cref="AreaTransitionObject.TransitionState"/>) and is written with 0x02bc updates (component 7
/// InteractionAction / 8 Transitionable) as it changes.
/// </summary>
public static partial class Game
{
    sealed record CampaignTransitionSpec(
        string Type,
        string? AreaId,
        string? Flag,
        byte OpenState = 2,
        byte FlagSyncState = 2,
        bool ScriptedOnEntry = true,
        bool CustomComponentOrder = false,
        double OpenDelaySeconds = 0);

    static readonly CampaignTransitionSpec[] CampaignTransitionSpecs =
    [
        new("Metadata/QuestObjects/SouthBeachTownEntrance", null, "a1q1-KilledHillock", OpenState: 3, FlagSyncState: 2),
        new("Metadata/QuestObjects/Act4/AscentTransition", "1_4_town", "a4q1-QuestComplete"),
        new("Metadata/QuestObjects/Act4/MineEntranceTransition", "1_4_town", "a4q2-UsedBanner"),
        new("Metadata/QuestObjects/Act4/RaptureTransition", "1_4_3_3", "a4q1-RaptureActivated"),
        new("Metadata/QuestObjects/Act4/CoreTransition", "1_4_6_3", "a4q5-QuestComplete"),
        new("Metadata/QuestObjects/Act4/MalachaiDepthsReturn", "1_4_6_3", null),
        new("Metadata/QuestObjects/Act4/MalachaiDeathPortal", MalachaiEncounter.Area, "a4q1-QuestComplete", ScriptedOnEntry: false, CustomComponentOrder: true),
        new("Metadata/Terrain/Act4/Area7/Objects/PortalDeviceTransition", "1_4_7", "a5q1-UsedResonator"),
        new("Metadata/MiscellaneousObjects/AreaTransitionMapMarkerTR", "1_4_4_3", "a4q3-KilledKaom"),
        new("Metadata/MiscellaneousObjects/AreaTransitionMapMarkerTR", "1_4_5_2", "a4q4-KilledDaresso"),
        new("Metadata/QuestObjects/Act7/TempleOfDecayEntrance", "2_7_11", "a7q7-DeliveredItems", OpenDelaySeconds: 9.3),
        new("Metadata/QuestObjects/Sewers/SewersGrateTransition", "2_8_2_2", Quests.InstanceFlag("SewersGrateOpened")),
    ];

    static CampaignTransitionSpec? FindCampaignTransitionSpec(string? type, string? areaId)
    {
        if (type is null) return null;
        CampaignTransitionSpec? fallback = null;
        foreach (var spec in CampaignTransitionSpecs)
        {
            if (!string.Equals(spec.Type, type, StringComparison.OrdinalIgnoreCase)) continue;
            if (spec.AreaId is not null && areaId is not null
                && string.Equals(spec.AreaId, areaId, StringComparison.OrdinalIgnoreCase))
                return spec;
            if (spec.AreaId is null) fallback = spec;
        }
        return fallback;
    }

    // Non-campaign transitions kept as their native type so the client's icon, animation and targetable scripts run
    // instead of collapsing to a plain AreaTransition. Most use Transitionable state 1 as visible/open.
    // AreaTransitionToggleableReverse is the opposite: create_untransitioned disables targeting, so a usable exit
    // must be prepared at the transitioned state.
    static readonly HashSet<string> VisibleTransitionableTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Metadata/Terrain/Leagues/Harvest/Objects/HarvestPortalToggleableReverseReturn",
        // Also in Act 6's 2_6_13 and MapWorldsArena; Grand Arena's exits must keep their native subtype after
        // a4q4-FinishedArenas. This is not a campaign gate.
        "Metadata/MiscellaneousObjects/AreaTransitionToggleableReverse",
        "Metadata/MiscellaneousObjects/PortalToggleableReverse",
        "Metadata/MiscellaneousObjects/PortalToggleableReverseSmall",
        "Metadata/MiscellaneousObjects/AreaTransitionToggleable",
        "Metadata/Terrain/Mountain/Belly/Objects/BellyArenaTransition",
        "Metadata/Terrain/EndGame/MapTribunal/Objects/BossRoomPortal1",
        "Metadata/Terrain/EndGame/MapTribunal/Objects/BossRoomPortal3",
    };

    static bool HasCampaignTransitionSpec(string? type)
    {
        if (type is null) return false;
        foreach (var spec in CampaignTransitionSpecs)
            if (string.Equals(spec.Type, type, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static bool KeepsCampaignTransitionableType(string? type) =>
        type is not null && (VisibleTransitionableTypes.Contains(type) || HasCampaignTransitionSpec(type));

    /// <summary>MinimapIcons override (row + 1) for transition types created as the plain AreaTransition fallback, whose
    /// own .ot type (when registered) carries the icon or sets it in a client-only script.</summary>
    static ushort CampaignTransitionMinimapIcon(string? type)
    {
        if (type is null) return 0;
        string? iconId = type switch
        {
            "Metadata/Terrain/Leagues/Harvest/Objects/HarvestPortalToggleableReverse"
                or "Metadata/Terrain/Leagues/Harvest/Objects/HarvestPortalToggleableReverseReturn" => "HarvestPortal",
            "Metadata/QuestObjects/Labyrinth/LabyrinthTrialPortal"
                or "Metadata/Terrain/Labyrinth/Objects/MapLabyrinthTrialReturnPortal"
                or "Metadata/MiscellaneousObjects/PortalToggleable"
                or "Metadata/MiscellaneousObjects/PortalToggleableSmall"
                or "Metadata/MiscellaneousObjects/PortalToggleableReverseSmall"
                or "Metadata/Terrain/EndGame/MapLaboratory/Objects/PortalToggleableSmall_BossEntrance"
                or "Metadata/Terrain/EndGame/MapLaboratory/Objects/PortalToggleableSmall_Pair1"
                or "Metadata/Terrain/EndGame/MapLaboratory/Objects/PortalToggleableSmall_Pair2"
                or "Metadata/Terrain/EndGame/MapLaboratory/Objects/PortalToggleableSmall_Pair3"
                or "Metadata/Terrain/EndGame/MapLaboratory/Objects/PortalToggleableSmall_Pair4" => "EntrancePortal",
            _ => null,
        };
        if (iconId is null) return 0;
        foreach (var row in GameServer.Core.ClientTables.TableOrEmpty("MinimapIcons"))
            if (string.Equals(row.TextOrNull("Id"), iconId, StringComparison.Ordinal))
                return (ushort)(row.Index + 1);
        return 0;
    }

    internal static bool AllowsCampaignCustomComponentOrder(string? type)
    {
        if (type is null) return false;
        foreach (var spec in CampaignTransitionSpecs)
            if (spec.CustomComponentOrder && string.Equals(spec.Type, type, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static IDisposable InstallCampaignTransitionHooks(string ownerId)
    {
        object token = new();
        var hooks = AreaTransitionCatalog.HandOverTransitionablePolicy(
            type => { _ = token; return KeepsCampaignTransitionableType(type); },
            type => { _ = token; return AllowsCampaignCustomComponentOrder(type); },
            type => { _ = token; return CampaignTransitionMinimapIcon(type); });
        var tick = GameEvents.AreaTick.Add(ownerId, GameEvents.Always((player, _) => TickCampaignRuntime(player)));
        var silkSins = GameEvents.AreaTick.Add(ownerId, GameEvents.InArea(SilkSinsArea, CheckSilkSinsIntro));
        return new CompositeCampaignTransitionRegistration(hooks, tick, silkSins);
    }

    static async Task TickCampaignRuntime(Player player)
    {
        if (HasPendingCampaignTransitions(player))
            await RetryPendingCampaignTransitions(player);
        if (player.Instance is { } instance)
        {
            if (instance.HasState(SinPendingAnyFlag))
                await ReconcilePendingSinEntrances(player);
            if (instance.HasState(BruteDeath.PendingSpectralFlag))
                await BruteDeath.ReconcilePendingSpectralDeaths(player);
        }
    }

    const string SilkSinsArea = "2_7_5_1";
    const string SilkSinsNpc = "Metadata/NPC/Act7/SilkSins";
    const ushort SilkSinsNpcRowFallback = 230;
    const ushort SilkSinsIntroAudioRowFallback = 1561;

    sealed class SilkSinsIntroStamp { public InstanceState? SpokenInstance; }
    static readonly RuleTable<Player, SilkSinsIntroStamp> SilkSinsIntroStamps = new();

    static async Task CheckSilkSinsIntro(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        if (player.Instance is not { } instance || !HasQuestObjectsModule(player)) return;
        var stamp = SilkSinsIntroStamps.GetOrCreateValue(player);
        if (ReferenceEquals(stamp.SpokenInstance, instance)) return;
        if (!ClientHasQuestFlag(player, "a7q3-SpawnSilk") || ClientHasQuestFlag(player, "a7q1-UsedKey")) return;
        string spokenFlag = Quests.InstanceFlag($"silk-sins-intro:{CharacterName(player)}");
        if (instance.HasState(spokenFlag))
        {
            stamp.SpokenInstance = instance;
            return;
        }
        uint silkId = 0;
        int sx = 0, sy = 0;
        lock (player.Npcs)
        {
            foreach (var (id, npc) in player.Npcs)
            {
                if (!string.Equals(npc.Npc.Id, SilkSinsNpc, StringComparison.Ordinal)) continue;
                silkId = id;
                sx = npc.X;
                sy = npc.Y;
                break;
            }
        }
        if (silkId == 0) return;
        var at = player.Walk.Position(AreaTime(player));
        if (Dist(at, (sx, sy)) > Quests.SightRange) return;
        stamp.SpokenInstance = instance;
        if (!instance.SetState(spokenFlag)) return;
        ushort npcRow = VoiceLines.NpcRow(SilkSinsNpc) ?? SilkSinsNpcRowFallback;
        ushort audioRow = VoiceLines.Row("SilkIntro") ?? SilkSinsIntroAudioRowFallback;
        await Send(player, InstanceNpcs.TextAudio(silkId, npcRow, audioRow, delayMs: 0, mode: 2),
            $"0x01c7 SilkSins intro 0x{silkId:x} (NPCs {npcRow}, NPCTextAudio {audioRow})");
    }

    sealed class CompositeCampaignTransitionRegistration(IDisposable hooks, IDisposable tick, IDisposable silkSins) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            silkSins.Dispose();
            tick.Dispose();
            hooks.Dispose();
        }
    }

    static bool HasQuestObjectsModule(Player player) => LeagueFor(player).Modules.Contains("QuestObjects");

    static bool NeedsReloadedTalk534Reconciliation(Player player)
    {
        if (player.Instance is not { } instance) return false;
        return HasPersistedTalk534NeedingReconcile(player, instance);
    }

    static bool HasCommittedUnsyncedCampaignTransition(Player player)
    {
        if (!HasQuestObjectsModule(player)) return false;
        foreach (var (id, transition) in player.Layout.AreaTransitions)
        {
            var spec = FindCampaignTransitionSpec(CampaignTransitionType(transition), player.Layout.Id);
            if (spec?.Flag is not { } flag) continue;
            if (IsFlagDeferredByTalk534(player, flag)) continue;
            if (string.Equals(spec.Type, MalachaiEncounter.MalachaiDeathPortalType, StringComparison.OrdinalIgnoreCase)
                && player.Instance?.HasState(MalachaiEncounter.DeathPortalReadyFlag) != true)
                continue;
            byte actual = ActualLayoutTransitionState(player, id, transition);
            byte target = ClientHasQuestFlag(player, flag) ? Math.Max(actual, spec.FlagSyncState) : (byte)1;
            if (actual == target) continue;
            bool shown;
            lock (player.Connection.ShownTransitions) shown = player.Connection.ShownTransitions.Contains(id);
            if (shown || spec.ScriptedOnEntry) return true;
        }
        return false;
    }

    static bool HasPendingCampaignTransitions(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return false;
        if (CampaignTransitionRuntimes.TryGetValue(player, out var runtime)
            && runtime.Area == player.Layout.Id && runtime.PendingStates.Count > 0)
            return true;
        if (NeedsReloadedTalk534Reconciliation(player)) return true;
        return HasCommittedUnsyncedCampaignTransition(player);
    }

    sealed class CampaignTransitionRuntime
    {
        public string Area = "";
        public readonly Dictionary<uint, byte> DeliveredStates = [];
        public readonly Dictionary<uint, (byte State, string Why)> PendingStates = [];
    }

    static readonly RuleTable<Player, CampaignTransitionRuntime> CampaignTransitionRuntimes = new();

    static CampaignTransitionRuntime CampaignTransitionRuntimeOf(Player player)
    {
        var state = CampaignTransitionRuntimes.GetOrCreateValue(player);
        if (state.Area != player.Layout.Id)
        {
            state.Area = player.Layout.Id;
            state.DeliveredStates.Clear();
            state.PendingStates.Clear();
        }
        return state;
    }

    static string CampaignTransitionUnlockKey(string characterName, string type) =>
        $"campaign-transition-unlock:{characterName}:{type}";

    static bool HasActiveTransitionOpenDelay(Player player, CampaignTransitionSpec spec)
    {
        if (spec.OpenDelaySeconds <= 0 || player.Instance is not { } instance) return false;
        string key = CampaignTransitionUnlockKey(CharacterName(player), spec.Type);
        if (!instance.ContentState.TryGetValue(key, out string? raw)) return false;
        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unlockUtcMs))
        {
            instance.ContentState.TryRemove(key, out _);
            return false;
        }
        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= unlockUtcMs)
        {
            instance.ContentState.TryRemove(key, out _);
            return false;
        }
        return true;
    }

    internal static string CampaignTransitionType(AreaTransitionObject transition) => transition.SourceType ?? transition.Type;

    /// <summary>Scripted closed gates keep their Wake=false create flag; ordinary exits stay awake as before.</summary>
    public static bool AreaTransitionCreateAwake(AreaTransitionObject transition) =>
        transition.Wake || !IsCampaignScriptedTransition(CampaignTransitionType(transition));

    /// <summary>Whether the exit is a scripted transition that exists from area entry in its closed/hidden state and is
    /// opened by a flag or a proximity script rather than appearing/disappearing with its gate flag.</summary>
    public static bool IsCampaignScriptedTransition(string? type)
    {
        if (type is null) return false;
        foreach (var spec in CampaignTransitionSpecs)
            if (spec.ScriptedOnEntry && string.Equals(spec.Type, type, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static byte CampaignTransitionOpenState(AreaTransitionObject transition, string? areaId = null) =>
        FindCampaignTransitionSpec(CampaignTransitionType(transition), areaId)?.OpenState ?? 2;

    static bool CampaignTransitionIsOpen(AreaTransitionObject transition, byte state, string? areaId = null) =>
        state >= CampaignTransitionOpenState(transition, areaId);

    internal static AreaTransitionObject ApplyCampaignTransitionState(AreaTransitionObject transition, byte state)
    {
        var components = AreaTransitionCatalog.ComponentsOf(transition.Type) ?? transition.Components;
        bool hasTransitionable = components?.Contains("Transitionable") == true;
        if (!hasTransitionable) return transition;
        state = AreaTransitionObject.NormalizeTransitionState(state);
        bool hasInteraction = components?.Contains("InteractionAction") == true;
        bool open = CampaignTransitionIsOpen(transition, state);
        return transition with
        {
            Components = components,
            Height = CampaignTransitionType(transition) == ResonatorDeviceType + "Transition" ? null : transition.Height,
            TransitionState = state,
            InteractionState = (byte)(hasInteraction && open ? 1 : 0),
            Wake = open,
        };
    }

    // The Grand Arena's wall doors and arena trapdoors keep this native type. The client creates them untransitioned,
    // which disables targeting, unless the server sends the transitioned state. They are ordinary in-level exits.
    const string GrandArenaAreaId = "1_4_5_2";
    const string ReverseArenaExitType = "Metadata/MiscellaneousObjects/AreaTransitionToggleableReverse";
    const byte ReverseArenaExitOpenState = 2;

    static byte InitialCampaignTransitionState(Player player, AreaTransitionObject transition)
    {
        var type = CampaignTransitionType(transition);
        if (FindCampaignTransitionSpec(type, player.Layout.Id) is not { } spec)
        {
            if (string.Equals(player.Layout.Id, GrandArenaAreaId, StringComparison.Ordinal)
                && string.Equals(type, ReverseArenaExitType, StringComparison.OrdinalIgnoreCase))
                return ReverseArenaExitOpenState;
            return transition.TransitionState is byte existing ? existing : (byte)1;
        }
        if (spec.Flag is null || !HasQuestObjectsModule(player)) return spec.OpenState;
        if (string.Equals(spec.Type, MalachaiEncounter.MalachaiDeathPortalType, StringComparison.OrdinalIgnoreCase))
            return player.Instance?.HasState(MalachaiEncounter.DeathPortalReadyFlag) == true
                && ClientHasQuestFlag(player, spec.Flag) ? spec.OpenState : (byte)1;
        return ClientHasQuestFlag(player, spec.Flag) ? spec.OpenState : (byte)1;
    }

    static byte ActualLayoutTransitionState(Player player, uint id, AreaTransitionObject transition)
    {
        var runtime = CampaignTransitionRuntimeOf(player);
        if (runtime.DeliveredStates.TryGetValue(id, out byte delivered))
            return AreaTransitionObject.NormalizeTransitionState(delivered);
        if (transition.TransitionState is byte layoutState)
            return AreaTransitionObject.NormalizeTransitionState(layoutState);
        return AreaTransitionObject.NormalizeTransitionState(InitialCampaignTransitionState(player, transition));
    }

    internal static byte CampaignTransitionStateOf(Player player, uint id, AreaTransitionObject transition) =>
        ActualLayoutTransitionState(player, id, transition);

    /// <summary>Normalizes every scripted transition of the player's layout before the entering batch is built: its wire
    /// component order and its initial one-based Transitionable state.</summary>
    public static void PrepareCampaignTransitions(Player player)
    {
        if (player.Layout.AreaTransitions.Length == 0) return;
        var runtime = CampaignTransitionRuntimeOf(player);
        foreach (var (id, transition) in player.Layout.AreaTransitions.ToArray())
        {
            if (!KeepsCampaignTransitionableType(CampaignTransitionType(transition))
                && transition.Components?.Contains("Transitionable") != true)
                continue;
            // The same terrain markers occur in maps. Keep the source for gate rules, but use
            // the ordinary exit on the wire outside the area that owns the script.
            if (HasCampaignTransitionSpec(transition.Type)
                && FindCampaignTransitionSpec(transition.Type, player.Layout.Id) is null)
            {
                string source = transition.SourceType ?? transition.Type;
                ushort minimapIcon = transition.MinimapIcon != 0 ? transition.MinimapIcon
                    : CampaignTransitionMinimapIcon(source);
                player.ReplaceAreaTransition(id, transition with
                {
                    SourceType = source,
                    Type = AreaTransitionObject.MetadataPath, Components = null, StateMachine = null,
                    TransitionState = null, MinimapIcon = minimapIcon, Wake = true,
                });
                continue;
            }
            var withComponents = transition.Components is null && AreaTransitionCatalog.ComponentsOf(transition.Type) is { } components
                ? transition with { Components = components } : transition;
            byte state = runtime.DeliveredStates.TryGetValue(id, out byte stored)
                ? AreaTransitionObject.NormalizeTransitionState(stored)
                : AreaTransitionObject.NormalizeTransitionState(InitialCampaignTransitionState(player, withComponents));
            runtime.DeliveredStates[id] = state;
            runtime.PendingStates.Remove(id);
            var updated = ApplyCampaignTransitionState(withComponents, state);
            if (!ReferenceEquals(updated, transition) || !Equals(updated.TransitionState, transition.TransitionState)
                || updated.Components is null && transition.Components is null)
                player.ReplaceAreaTransition(id, updated);
        }
    }

    /// <summary>Changes a scripted transition's state in place and sends 0x02bc updates for its InteractionAction and
    /// Transitionable components (component 7 and 8 of the standard AreaTransition order). Failed deliveries are retained
    /// as pending and retried on subsequent syncs so a committed quest flag never leaves a scripted exit closed.</summary>
    public static async Task<bool> SetCampaignTransitionState(Player player, uint id, byte state, string why,
        bool syncClient = true)
    {
        var entry = player.Layout.AreaTransitions.FirstOrDefault(e => e.Id == id);
        if (entry.Transition is null) return false;
        state = AreaTransitionObject.NormalizeTransitionState(state);
        var runtime = CampaignTransitionRuntimeOf(player);
        byte before = ActualLayoutTransitionState(player, id, entry.Transition);
        if (before == state)
        {
            runtime.DeliveredStates[id] = state;
            runtime.PendingStates.Remove(id);
            return false;
        }
        var updated = ApplyCampaignTransitionState(entry.Transition, state);
        if (!syncClient || !player.Connection.PlayerSent || player.Closed || player.LeavingArea)
        {
            runtime.DeliveredStates[id] = state;
            runtime.PendingStates.Remove(id);
            player.ReplaceAreaTransition(id, updated);
            return true;
        }
        bool shown;
        lock (player.Connection.ShownTransitions) shown = player.Connection.ShownTransitions.Contains(id);
        if (!shown)
        {
            runtime.DeliveredStates[id] = state;
            runtime.PendingStates.Remove(id);
            player.ReplaceAreaTransition(id, updated);
            return true;
        }
        runtime.PendingStates[id] = (state, why);
        var components = updated.Components ?? AreaTransitionCatalog.ComponentsOf(updated.Type);
        int ia = components?.Contains("InteractionAction") == true
            ? AreaTransitionCatalog.ComponentIndex(updated.Type, "InteractionAction") : -1;
        int tr = areaTransitionableIndex(updated);
        bool delivered = false;
        // Initial exits are part of SendPlayer, so the shared delta may have no private viewer registered.
        // The flag and layout state belong to this character alone.
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            bool sent = true;
            if (QuestKillCommitOutput is not null)
            {
                if (ia >= 0)
                    await SendWorldRecord(player, id, InstanceEntities.ComponentUpdate(id, (byte)ia, [updated.InteractionState]),
                        $"0x02bc area transition 0x{id:x} {updated.Type.Split('/')[^1]} InteractionAction → {updated.InteractionState} ({why})");
                if (tr >= 0)
                    await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)tr, state),
                        $"0x02bc area transition 0x{id:x} {updated.Type.Split('/')[^1]} Transitionable → {state} ({why})");
            }
            else
            {
                if (ia >= 0)
                    sent = await SendWorldRecord(player, id, () => InstanceEntities.ComponentUpdate(id, (byte)ia, [updated.InteractionState]),
                        $"0x02bc area transition 0x{id:x} {updated.Type.Split('/')[^1]} InteractionAction → {updated.InteractionState} ({why})");
                if (sent && tr >= 0)
                    sent = await SendWorldRecord(player, id, () => InstanceEntities.TransitionableUpdate(id, (byte)tr, state),
                        $"0x02bc area transition 0x{id:x} {updated.Type.Split('/')[^1]} Transitionable → {state} ({why})");
            }
            // An exit created asleep can animate its doors on a component update but has no
            // clickable destination label until it enters the client's wake zone.
            bool awake = AreaTransitionCreateAwake(updated);
            if (sent && awake != AreaTransitionCreateAwake(entry.Transition))
            {
                byte[] wake = awake ? InstanceProtocol.EnterWakeZone(id) : InstanceProtocol.LeaveWakeZone(id);
                string log = $"area transition 0x{id:x} {(awake ? "enters" : "leaves")} wake zone ({why})";
                if (QuestKillCommitOutput is not null) await SendWorldRecord(player, id, wake, log);
                else sent = await SendWorldRecord(player, id, () => wake, log);
            }
            delivered = sent;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (GameServer.Core.Diagnostics.ServerTrace.Packets)
                Console.WriteLine($"[gateway] Campaign transition 0x{id:x} update failed for {player.Connection.Remote}: {ex.Message}");
            delivered = false;
        }
        finally { Program.ViewOf.Value = previousView; }
        if (!delivered)
        {
            // Keep pending state so the next AreaTick / flag sync / interaction retries delivery.
            runtime.PendingStates[id] = (state, why);
            return false;
        }
        runtime.DeliveredStates[id] = state;
        runtime.PendingStates.Remove(id);
        var deliveredSpec = FindCampaignTransitionSpec(CampaignTransitionType(updated), player.Layout.Id);
        if (deliveredSpec is { OpenDelaySeconds: > 0 } && player.Instance is { } inst)
        {
            string unlockKey = CampaignTransitionUnlockKey(CharacterName(player), deliveredSpec.Type);
            if (before < deliveredSpec.OpenState && state >= deliveredSpec.OpenState)
            {
                long unlockUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    + (long)Math.Round(deliveredSpec.OpenDelaySeconds * 1000);
                inst.ContentState[unlockKey] = unlockUtcMs.ToString(CultureInfo.InvariantCulture);
            }
            else if (state < deliveredSpec.OpenState)
                inst.ContentState.TryRemove(unlockKey, out _);
        }
        player.ReplaceAreaTransition(id, updated);
        return true;
    }

    static int areaTransitionableIndex(AreaTransitionObject transition) =>
        AreaTransitionCatalog.ComponentIndex(transition.Type, "Transitionable");

    /// <summary>Whether the exit may be used now: scripted exits require their quest flag and their actual delivered/layout
    /// open state; normal exits are unchanged. The client also disables untransitioned scripted exits, so this guards the
    /// server's walk estimate and refusal.</summary>
    static bool CampaignTransitionFlagOpen(Player player, AreaTransitionObject transition)
    {
        if (!HasQuestObjectsModule(player)) return true;
        var spec = FindCampaignTransitionSpec(CampaignTransitionType(transition), player.Layout.Id);
        if (spec?.Flag is null) return true;
        return ClientHasQuestFlag(player, spec.Flag);
    }

    public static bool CampaignTransitionUsable(Player player, AreaTransitionObject transition)
    {
        if (!HasQuestObjectsModule(player)) return true;
        var type = CampaignTransitionType(transition);
        if (FindCampaignTransitionSpec(type, player.Layout.Id) is not { ScriptedOnEntry: true } spec) return true;
        // Re-derive the flag requirement instead of trusting the cached state: a removed quest flag closes the exit
        // even if no 0x02bc update reached the client yet.
        if (!CampaignTransitionFlagOpen(player, transition)) return false;
        uint id = TransitionIdOf(player, transition);
        byte state = id != 0
            ? ActualLayoutTransitionState(player, id, transition)
            : transition.TransitionState is byte layoutState
                ? AreaTransitionObject.NormalizeTransitionState(layoutState)
                : (byte)1;
        if (!CampaignTransitionIsOpen(transition, state, player.Layout.Id)) return false;
        return !HasActiveTransitionOpenDelay(player, spec);
    }

    static bool IsFlagDeferredByTalk534(Player player, string flag)
    {
        var pending = GetOrRestorePendingTalk534(player);
        if (pending is null) return false;
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, pending.Instance)
            || player.Layout.Id != pending.Area || player.TalkingTo != pending.NpcId)
            return false;
        return pending.DeferrableFlags.Contains(flag);
    }

    /// <summary>Retries pending transition deliveries recorded in <c>PendingStates</c> and reconciles committed quest
    /// flags whose scripted layout transition is still behind its target state (including after a module reload),
    /// skipping any flag currently deferred by an active row 534 talk until dialogue teardown.</summary>
    public static async Task RetryPendingCampaignTransitions(Player player, string why = "pending campaign transition retry")
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        await ReconcileStalePendingTalk534(player);
        var runtime = CampaignTransitionRuntimeOf(player);
        bool hasQuestObjects = HasQuestObjectsModule(player);
        foreach (var (id, transition) in player.Layout.AreaTransitions.ToArray())
        {
            var spec = FindCampaignTransitionSpec(CampaignTransitionType(transition), player.Layout.Id);
            if (spec?.Flag is { } deferredFlag && IsFlagDeferredByTalk534(player, deferredFlag))
                continue;
            if (runtime.PendingStates.TryGetValue(id, out var pending))
            {
                byte actual = ActualLayoutTransitionState(player, id, transition);
                if (actual != pending.State)
                    await SetCampaignTransitionState(player, id, pending.State, pending.Why);
                else
                    runtime.PendingStates.Remove(id);
                continue;
            }
            if (!hasQuestObjects || spec?.Flag is not { } flag) continue;
            if (string.Equals(spec.Type, MalachaiEncounter.MalachaiDeathPortalType, StringComparison.OrdinalIgnoreCase)
                && player.Instance?.HasState(MalachaiEncounter.DeathPortalReadyFlag) != true)
                continue;
            byte current = ActualLayoutTransitionState(player, id, transition);
            byte target = ClientHasQuestFlag(player, flag) ? Math.Max(current, spec.FlagSyncState) : (byte)1;
            if (current != target)
                await SetCampaignTransitionState(player, id, target, why);
        }
    }


    static readonly RuleTable<(uint Id, TransitionEffect Effect)[], HashSet<uint>> CraterEffects = new();

    static HashSet<uint> CachedSlavePensCraterEffectIds(Player player)
    {
        if (player.Layout.Id != "1_5_1") return [];
        return CraterEffects.GetValue(player.Layout.Effects, FindCraterEffects);
    }

    /// <summary>The specifically placed Slave Pens crater effect instances (one GlowyFX + one SlavePensIntroGround
    /// closest to each other). Other effects of those types in the area keep TransitionEffect.FinalState.</summary>
    public static HashSet<uint> SlavePensCraterEffectIds(Player player) =>
        [.. CachedSlavePensCraterEffectIds(player)];

    static HashSet<uint> FindCraterEffects((uint Id, TransitionEffect Effect)[] effects)
    {
        var ids = new HashSet<uint>();
        var glows = effects.Where(e =>
            e.Effect.Type == "Metadata/MiscellaneousObjects/AreaTransitionEffects/GlowyFX").ToArray();
        var grounds = effects.Where(e =>
            e.Effect.Type == "Metadata/MiscellaneousObjects/AreaTransitionEffects/SlavePensIntroGround").ToArray();
        if (glows.Length == 0 || grounds.Length == 0) return ids;
        (uint Id, int Dist) best = (0, int.MaxValue);
        uint bestGround = 0;
        foreach (var g in glows)
            foreach (var gr in grounds)
            {
                long dx = g.Effect.X - gr.Effect.X, dy = g.Effect.Y - gr.Effect.Y;
                int d = (int)Math.Min(int.MaxValue, dx * dx + dy * dy);
                if (d < best.Dist) { best = (g.Id, d); bestGround = gr.Id; }
            }
        if (best.Id != 0) { ids.Add(best.Id); ids.Add(bestGround); }
        return ids;
    }

    /// <summary>Initial Transitionable state of an area transition effect (TransitionEffect): only the Slave Pens
    /// crater's specifically placed GlowyFX/SlavePensIntroGround play 1 → 2 (+0.75 s) → 3 (+4.7 s); other effects use
    /// FinalState.</summary>
    public static byte TransitionEffectInitialState(Player player, uint id, TransitionEffect effect)
    {
        if (player.Layout.Id != "1_5_1") return TransitionEffect.FinalState;
        if (!CachedSlavePensCraterEffectIds(player).Contains(id)) return TransitionEffect.FinalState;
        if (player.Instance is { } instance && instance.ContentState.TryGetValue("slave_pens_intro_state", out var text)
            && byte.TryParse(text, out byte state)) return state;
        return 1;
    }

    static uint TransitionIdOf(Player player, AreaTransitionObject transition)
    {
        foreach (var (id, t) in player.Layout.AreaTransitions)
            if (ReferenceEquals(t, transition) || Equals(t, transition)) return id;
        return 0;
    }

    /// <summary>Brings scripted exits in line with quest flags after a flag change: closes the gap between the flag and the
    /// transition's state (SouthBeachTownEntrance 1→2, RaptureTransition/AscentTransition/MineEntranceTransition/CoreTransition
    /// 1→2, Kaom/Daresso map markers 1→2).</summary>
    public static async Task SyncCampaignTransitionsForFlags(Player player, IReadOnlyCollection<string> effective)
    {
        if (effective.Count == 0) return;
        if (!HasQuestObjectsModule(player)) return;
        foreach (var (id, transition) in player.Layout.AreaTransitions.ToArray())
        {
            var spec = FindCampaignTransitionSpec(CampaignTransitionType(transition), player.Layout.Id);
            if (spec?.Flag is not { } flag || !effective.Contains(flag)) continue;
            if (IsFlagDeferredByTalk534(player, flag)) continue;
            if (string.Equals(spec.Type, MalachaiEncounter.MalachaiDeathPortalType, StringComparison.OrdinalIgnoreCase)
                && player.Instance?.HasState(MalachaiEncounter.DeathPortalReadyFlag) != true)
                continue;
            byte next;
            if (ClientHasQuestFlag(player, flag))
            {
                byte current = ActualLayoutTransitionState(player, id, transition);
                next = Math.Max(current, spec.FlagSyncState);
            }
            else next = 1;
            await SetCampaignTransitionState(player, id, next, "quest flags " + string.Join(", ", effective));
        }
        await RetryPendingCampaignTransitions(player, "quest flags " + string.Join(", ", effective));
    }

    const string ResonatorDeviceType = "Metadata/Terrain/Act4/Area7/Objects/PortalDevice";
    const string ResonatorLeverType = ResonatorDeviceType + "Lever";

    sealed class ResonatorAttemptState
    {
        public InstanceState? Instance;
        public long Generation;
    }

    static readonly RuleTable<Player, ResonatorAttemptState> ResonatorAttempts = new();

    static long NextResonatorAttempt(Player player, InstanceState instance, out ResonatorAttemptState attemptState)
    {
        attemptState = ResonatorAttempts.GetOrCreateValue(player);
        lock (attemptState)
        {
            attemptState.Instance = instance;
            return ++attemptState.Generation;
        }
    }

    static bool IsCurrentResonatorAttempt(ResonatorAttemptState attemptState, InstanceState instance, long token)
    {
        lock (attemptState)
            return ReferenceEquals(attemptState.Instance, instance) && attemptState.Generation == token;
    }

    /// <summary>The Ascent's Resonator lever (3.5): pulling it immediately transitions PortalDeviceLever (comp 3
    /// InteractionAction 0, comp 4 Transitionable 2) and PortalDevice (comp 3 Transitionable 2), then after 2.6 s sets
    /// a5q1-UsedResonator and transitions PortalDeviceTransition (comp 7 InteractionAction 1, comp 8 Transitionable 2:
    /// restores the "Oriath Portal" label, EntrancePortal icon and clip 2→0).</summary>
    public static async Task UseResonatorLever(Player player, InstanceTransfer.UseSkillOnObject use,
        Quests.ObjectRule rule, GlyphQuest.Placement at, QuestObjectTypes.Info info, double requestedAt)
    {
        var instance = player.Instance;
        if (instance is null) return;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, info.Size, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player uses the Resonator lever 0x{use.TargetId:x} from ({here.X}, {here.Y})",
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || !ReferenceEquals(player.Instance, instance)) return;
        try
        {
            if (!GameServer.Core.World.PlayerWalk.InReach(stop, (at.X, at.Y), info.Size, player.Layout.Walkable))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} ResonatorLever: out of reach from ({stop.X}, {stop.Y})");
                return;
            }
            if (ClientHasQuestFlag(player, "a5q1-UsedResonator"))
            {
                await SyncCampaignTransitionsForFlags(player, ["a5q1-UsedResonator"]);
                Console.WriteLine($"[gateway] {player.Connection.Remote} ResonatorLever: already used");
                return;
            }
            uint? leverId = null, deviceId = null;
            lock (player.QuestObjects)
                foreach (var (id, value) in player.QuestObjects)
                {
                    if (value.Rule.ObjectType == ResonatorLeverType) leverId = id;
                    else if (value.Rule.ObjectType == ResonatorDeviceType) deviceId = id;
                }
            int leverIa = AreaTransitionCatalog.ComponentIndex(ResonatorLeverType, "InteractionAction");
            int leverTr = AreaTransitionCatalog.ComponentIndex(ResonatorLeverType, "Transitionable");
            int deviceTr = AreaTransitionCatalog.ComponentIndex(ResonatorDeviceType, "Transitionable");
            long attemptToken = NextResonatorAttempt(player, instance, out var attemptState);
            bool startedSpinUp = false;
            bool committed = false;
            try
            {
                if (leverId is uint lever)
                {
                    if (leverIa >= 0)
                    {
                        startedSpinUp = true;
                        await Private(player, () => SendWorldRecord(player, lever, InstanceEntities.ComponentUpdate(lever, (byte)leverIa, [0]),
                            $"0x02bc PortalDeviceLever 0x{lever:x} InteractionAction → 0"));
                    }
                    if (leverTr >= 0)
                    {
                        startedSpinUp = true;
                        await Private(player, () => SendWorldRecord(player, lever, InstanceEntities.TransitionableUpdate(lever, (byte)leverTr, 2),
                            $"0x02bc PortalDeviceLever 0x{lever:x} Transitionable → 2"));
                    }
                }
                if (deviceId is uint device && deviceTr >= 0)
                {
                    startedSpinUp = true;
                    await Private(player, () => SendWorldRecord(player, device, InstanceEntities.TransitionableUpdate(device, (byte)deviceTr, 2),
                        $"0x02bc PortalDevice 0x{device:x} Transitionable → 2"));
                }
                Console.WriteLine($"[gateway] {player.Connection.Remote} Resonator lever pulled: PortalDeviceLever/PortalDevice transitioned; 2.6 s spin-up");
                await AreaDelay(player, 2.6);
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)
                    || !PlayerActionCurrent(player, action) || player.Layout.Id != "1_4_7"
                    || !IsCurrentResonatorAttempt(attemptState, instance, attemptToken)) return;
                await SetQuestFlags(player, ["a5q1-UsedResonator"]);
                await SyncCampaignTransitionsForFlags(player, ["a5q1-UsedResonator"]);
                committed = true;
            }
            finally
            {
                if (startedSpinUp && !committed && !player.Closed && !player.LeavingArea
                    && ReferenceEquals(player.Instance, instance) && player.Layout.Id == "1_4_7"
                    && IsCurrentResonatorAttempt(attemptState, instance, attemptToken)
                    && !ClientHasQuestFlag(player, "a5q1-UsedResonator"))
                {
                    if (leverId is uint lever)
                    {
                        if (leverTr >= 0)
                            await Private(player, () => SendWorldRecord(player, lever, InstanceEntities.TransitionableUpdate(lever, (byte)leverTr, 1),
                                $"0x02bc PortalDeviceLever 0x{lever:x} Transitionable → 1 (cancelled)"));
                        if (leverIa >= 0)
                            await Private(player, () => SendWorldRecord(player, lever, InstanceEntities.ComponentUpdate(lever, (byte)leverIa, [1]),
                                $"0x02bc PortalDeviceLever 0x{lever:x} InteractionAction → 1 (cancelled)"));
                    }
                    if (deviceId is uint device && deviceTr >= 0)
                    {
                        await Private(player, () => SendWorldRecord(player, device, InstanceEntities.TransitionableUpdate(device, (byte)deviceTr, 1),
                            $"0x02bc PortalDevice 0x{device:x} Transitionable → 1 (cancelled)"));
                    }
                }
            }
        }
        finally
        {
            if (PlayerActionCurrent(player, action) && ReferenceEquals(player.Instance, instance))
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                    still: () => PlayerActionCurrent(player, action) && ReferenceEquals(player.Instance, instance));
        }
    }

}
