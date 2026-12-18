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
    sealed class CampaignTransitionRuntime
    {
        public string Area = "";
        public readonly Dictionary<uint, byte> States = [];
    }

    static readonly RuleTable<Player, CampaignTransitionRuntime> CampaignTransitionRuntimes = new();

    static CampaignTransitionRuntime CampaignTransitionRuntimeOf(Player player)
    {
        var state = CampaignTransitionRuntimes.GetOrCreateValue(player);
        if (state.Area != player.Layout.Id)
        {
            state.Area = player.Layout.Id;
            state.States.Clear();
        }
        return state;
    }

    internal static string CampaignTransitionType(AreaTransitionObject transition) => transition.SourceType ?? transition.Type;

    /// <summary>Scripted closed gates keep their Wake=false create flag; ordinary exits stay awake as before.</summary>
    public static bool AreaTransitionCreateAwake(AreaTransitionObject transition) =>
        transition.Wake || !IsCampaignScriptedTransition(CampaignTransitionType(transition));

    /// <summary>Whether the exit is a scripted transition that exists from area entry in its closed/hidden state and is
    /// opened by a flag or a proximity script rather than appearing/disappearing with its gate flag.</summary>
    public static bool IsCampaignScriptedTransition(string? type) => type is
        "Metadata/QuestObjects/SouthBeachTownEntrance"
        or "Metadata/QuestObjects/Act4/AscentTransition"
        or "Metadata/QuestObjects/Act4/MineEntranceTransition"
        or "Metadata/QuestObjects/Act4/RaptureTransition"
        or "Metadata/QuestObjects/Act4/CoreTransition"
        or "Metadata/QuestObjects/Act4/MalachaiDepthsReturn"
        or "Metadata/Terrain/Act4/Area7/Objects/PortalDeviceTransition"
        or "Metadata/MiscellaneousObjects/AreaTransitionMapMarkerTR"
        or "Metadata/MiscellaneousObjects/AreaTransitionToggleableReverse";

    static bool CampaignTransitionIsOpen(AreaTransitionObject transition, byte state) =>
        CampaignTransitionType(transition) == "Metadata/QuestObjects/SouthBeachTownEntrance"
            ? state >= 3
            : state >= 2;

    internal static AreaTransitionObject ApplyCampaignTransitionState(AreaTransitionObject transition, byte state)
    {
        var components = AreaTransitionCatalog.ComponentsOf(transition.Type) ?? transition.Components;
        bool hasTransitionable = components?.Contains("Transitionable") == true;
        if (!hasTransitionable) return transition;
        state = AreaTransitionObject.NormalizeTransitionState(state);
        bool hasInteraction = components?.Contains("InteractionAction") == true;
        return transition with
        {
            Components = components,
            TransitionState = state,
            InteractionState = (byte)(hasInteraction && CampaignTransitionIsOpen(transition, state) ? 1 : 0),
            Wake = CampaignTransitionIsOpen(transition, state),
        };
    }

    static byte InitialCampaignTransitionState(Player player, AreaTransitionObject transition)
    {
        var type = CampaignTransitionType(transition);
        bool Has(string flag) => ClientHasQuestFlag(player, flag);
        return type switch
        {
            "Metadata/QuestObjects/SouthBeachTownEntrance" => Has("a1q1-KilledHillock") ? (byte)3 : (byte)1,
            "Metadata/QuestObjects/Act4/AscentTransition" => Has("a4q1-QuestComplete") ? (byte)2 : (byte)1,
            "Metadata/QuestObjects/Act4/MineEntranceTransition" => Has("a4q2-UsedBanner") ? (byte)2 : (byte)1,
            "Metadata/QuestObjects/Act4/RaptureTransition" => Has("a4q1-RaptureActivated") ? (byte)2 : (byte)1,
            "Metadata/QuestObjects/Act4/CoreTransition" => Has("a4q5-QuestComplete") ? (byte)2 : (byte)1,
            "Metadata/Terrain/Act4/Area7/Objects/PortalDeviceTransition" => Has("a5q1-UsedResonator") ? (byte)2 : (byte)1,
            "Metadata/QuestObjects/Act4/MalachaiDepthsReturn" => (byte)2,
            "Metadata/QuestObjects/Act4/MalachaiDeathPortal" =>
                player.Layout.Id == MalachaiEncounter.Area
                && player.Instance?.HasState(MalachaiEncounter.DeathPortalReadyFlag) == true
                && Has("a4q1-QuestComplete") ? (byte)2 : (byte)1,
            "Metadata/MiscellaneousObjects/AreaTransitionMapMarkerTR" => player.Layout.Id switch
            {
                "1_4_4_3" => Has("a4q3-KilledKaom") ? (byte)2 : (byte)1,
                "1_4_5_2" => Has("a4q4-KilledDaresso") ? (byte)2 : (byte)1,
                _ => (byte)2,
            },
            "Metadata/MiscellaneousObjects/AreaTransitionToggleableReverse" => player.Layout.Id == "1_4_5_2"
                && !Has("a4q4-FinishedArenas") ? (byte)1 : (byte)2,
            _ => (byte)2,
        };
    }

    internal static byte CampaignTransitionStateOf(Player player, uint id, AreaTransitionObject transition)
    {
        var runtime = CampaignTransitionRuntimeOf(player);
        if (runtime.States.TryGetValue(id, out byte stored)) return stored;
        byte initial = AreaTransitionObject.NormalizeTransitionState(InitialCampaignTransitionState(player, transition));
        runtime.States[id] = initial;
        return initial;
    }

    /// <summary>Normalizes every scripted transition of the player's layout before the entering batch is built: its wire
    /// component order and its initial one-based Transitionable state.</summary>
    public static void PrepareCampaignTransitions(Player player)
    {
        if (player.Layout.AreaTransitions.Length == 0) return;
        var runtime = CampaignTransitionRuntimeOf(player);
        foreach (var (id, transition) in player.Layout.AreaTransitions.ToArray())
        {
            if (!AreaTransitionCatalog.KeepsTransitionableType(CampaignTransitionType(transition))
                && transition.Components?.Contains("Transitionable") != true)
                continue;
            var withComponents = transition.Components is null && AreaTransitionCatalog.ComponentsOf(transition.Type) is { } components
                ? transition with { Components = components } : transition;
            byte state = runtime.States.TryGetValue(id, out byte stored)
                ? AreaTransitionObject.NormalizeTransitionState(stored)
                : AreaTransitionObject.NormalizeTransitionState(InitialCampaignTransitionState(player, withComponents));
            runtime.States[id] = state;
            var updated = ApplyCampaignTransitionState(withComponents, state);
            if (!ReferenceEquals(updated, transition) || !Equals(updated.TransitionState, transition.TransitionState)
                || updated.Components is null && transition.Components is null)
                player.ReplaceAreaTransition(id, updated);
        }
    }

    /// <summary>Changes a scripted transition's state in place and sends 0x02bc updates for its InteractionAction and
    /// Transitionable components (component 7 and 8 of the standard AreaTransition order).</summary>
    public static async Task<bool> SetCampaignTransitionState(Player player, uint id, byte state, string why,
        bool syncClient = true)
    {
        var entry = player.Layout.AreaTransitions.FirstOrDefault(e => e.Id == id);
        if (entry.Transition is null) return false;
        state = AreaTransitionObject.NormalizeTransitionState(state);
        var runtime = CampaignTransitionRuntimeOf(player);
        byte before = runtime.States.TryGetValue(id, out byte stored)
            ? AreaTransitionObject.NormalizeTransitionState(stored)
            : CampaignTransitionStateOf(player, id, entry.Transition);
        if (before == state) return false;
        var updated = ApplyCampaignTransitionState(entry.Transition, state);
        if (!syncClient || !player.Connection.PlayerSent || player.Closed || player.LeavingArea)
        {
            runtime.States[id] = state;
            player.ReplaceAreaTransition(id, updated);
            return true;
        }
        bool shown;
        lock (player.Connection.ShownTransitions) shown = player.Connection.ShownTransitions.Contains(id);
        if (!shown)
        {
            runtime.States[id] = state;
            player.ReplaceAreaTransition(id, updated);
            return true;
        }
        var components = updated.Components ?? AreaTransitionCatalog.ComponentsOf(updated.Type);
        bool delivered = true;
        if (components?.Contains("InteractionAction") == true && AreaTransitionCatalog.ComponentIndex(updated.Type, "InteractionAction") is int ia and >= 0)
            delivered = await SendWorldRecord(player, id, () => InstanceEntities.ComponentUpdate(id, (byte)ia, [updated.InteractionState]),
                $"0x02bc area transition 0x{id:x} {updated.Type.Split('/')[^1]} InteractionAction → {updated.InteractionState} ({why})");
        if (delivered && areaTransitionableIndex(updated) is int tr and >= 0)
            delivered = await SendWorldRecord(player, id, () => InstanceEntities.TransitionableUpdate(id, (byte)tr, state),
                $"0x02bc area transition 0x{id:x} {updated.Type.Split('/')[^1]} Transitionable → {state} ({why})");
        if (!delivered) return false;
        runtime.States[id] = state;
        player.ReplaceAreaTransition(id, updated);
        return true;
    }

    static int areaTransitionableIndex(AreaTransitionObject transition) =>
        AreaTransitionCatalog.ComponentIndex(transition.Type, "Transitionable");

    /// <summary>Whether the exit may be used now: scripted exits require their open state; normal exits are unchanged.
    /// The client also disables untransitioned scripted exits, so this guards the server's walk estimate and refusal.</summary>
    static bool CampaignTransitionFlagOpen(Player player, AreaTransitionObject transition)
    {
        var type = CampaignTransitionType(transition);
        bool Has(string flag) => ClientHasQuestFlag(player, flag);
        return type switch
        {
            "Metadata/QuestObjects/SouthBeachTownEntrance" => Has("a1q1-KilledHillock"),
            "Metadata/QuestObjects/Act4/AscentTransition" => Has("a4q1-QuestComplete"),
            "Metadata/QuestObjects/Act4/MineEntranceTransition" => Has("a4q2-UsedBanner"),
            "Metadata/QuestObjects/Act4/RaptureTransition" => Has("a4q1-RaptureActivated"),
            "Metadata/QuestObjects/Act4/CoreTransition" => Has("a4q5-QuestComplete"),
            "Metadata/Terrain/Act4/Area7/Objects/PortalDeviceTransition" => Has("a5q1-UsedResonator"),
            "Metadata/MiscellaneousObjects/AreaTransitionMapMarkerTR" when player.Layout.Id == "1_4_4_3" => Has("a4q3-KilledKaom"),
            "Metadata/MiscellaneousObjects/AreaTransitionMapMarkerTR" when player.Layout.Id == "1_4_5_2" => Has("a4q4-KilledDaresso"),
            "Metadata/MiscellaneousObjects/AreaTransitionToggleableReverse" when player.Layout.Id == "1_4_5_2" => Has("a4q4-FinishedArenas"),
            _ => true,
        };
    }

    public static bool CampaignTransitionUsable(Player player, AreaTransitionObject transition)
    {
        var type = CampaignTransitionType(transition);
        if (!IsCampaignScriptedTransition(type)) return true;
        // Re-derive the flag requirement instead of trusting the cached state: a removed quest flag closes the exit
        // even if no 0x02bc update reached the client yet.
        if (!CampaignTransitionFlagOpen(player, transition)) return false;
        byte state = CampaignTransitionStateOf(player, TransitionIdOf(player, transition), transition);
        return type switch
        {
            "Metadata/QuestObjects/SouthBeachTownEntrance" => state >= 3,
            "Metadata/QuestObjects/Act4/RaptureTransition" => state >= 2,
            "Metadata/QuestObjects/Act4/CoreTransition" => state >= 2,
            "Metadata/QuestObjects/Act4/MalachaiDepthsReturn" => state >= 2,
            "Metadata/MiscellaneousObjects/AreaTransitionMapMarkerTR" => state >= 2,
            "Metadata/MiscellaneousObjects/AreaTransitionToggleableReverse" => state >= 2,
            _ => state >= 2,
        };
    }


    /// <summary>The specifically placed Slave Pens crater effect instances (one GlowyFX + one SlavePensIntroGround
    /// closest to each other). Other effects of those types in the area keep TransitionEffect.FinalState.</summary>
    public static HashSet<uint> SlavePensCraterEffectIds(Player player)
    {
        var ids = new HashSet<uint>();
        if (player.Layout.Id != "1_5_1") return ids;
        var glows = player.Layout.Effects.Where(e => e.Effect.Type == "Metadata/MiscellaneousObjects/AreaTransitionEffects/GlowyFX").ToArray();
        var grounds = player.Layout.Effects.Where(e => e.Effect.Type == "Metadata/MiscellaneousObjects/AreaTransitionEffects/SlavePensIntroGround").ToArray();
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
        if (!SlavePensCraterEffectIds(player).Contains(id)) return TransitionEffect.FinalState;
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
        bool Has(string flag) => ClientHasQuestFlag(player, flag);
        foreach (var (id, transition) in player.Layout.AreaTransitions.ToArray())
        {
            var type = CampaignTransitionType(transition);
            string? flag = type switch
            {
                "Metadata/QuestObjects/SouthBeachTownEntrance" => "a1q1-KilledHillock",
                "Metadata/QuestObjects/Act4/AscentTransition" => "a4q1-QuestComplete",
                "Metadata/QuestObjects/Act4/MineEntranceTransition" => "a4q2-UsedBanner",
                "Metadata/QuestObjects/Act4/RaptureTransition" => "a4q1-RaptureActivated",
                "Metadata/QuestObjects/Act4/CoreTransition" => "a4q5-QuestComplete",
                "Metadata/Terrain/Act4/Area7/Objects/PortalDeviceTransition" => "a5q1-UsedResonator",
                "Metadata/MiscellaneousObjects/AreaTransitionMapMarkerTR" when player.Layout.Id == "1_4_4_3" => "a4q3-KilledKaom",
                "Metadata/MiscellaneousObjects/AreaTransitionMapMarkerTR" when player.Layout.Id == "1_4_5_2" => "a4q4-KilledDaresso",
                "Metadata/MiscellaneousObjects/AreaTransitionToggleableReverse" when player.Layout.Id == "1_4_5_2" => "a4q4-FinishedArenas",
                _ => null,
            };
            if (flag is null || !effective.Contains(flag)) continue;
            byte next;
            if (Has(flag))
            {
                if (type == "Metadata/QuestObjects/SouthBeachTownEntrance")
                {
                    byte current = CampaignTransitionStateOf(player, id, transition);
                    next = current >= 3 ? (byte)3 : (byte)2;
                }
                else next = 2;
            }
            else next = 1;
            await SetCampaignTransitionState(player, id, next, "quest flags " + string.Join(", ", effective));
        }
    }
    /// <summary>The Ascent's Resonator lever (3.5): pulling it immediately transitions PortalDeviceLever (comp 3
    /// InteractionAction 0, comp 4 Transitionable 2) and PortalDevice (comp 3 Transitionable 2), then after 2.6 s sets
    /// a5q1-UsedResonator and transitions PortalDeviceTransition (comp 7 InteractionAction 1, comp 8 Transitionable 2:
    /// restores the "Oriath Portal" label, EntrancePortal icon and clip 2→0).</summary>
    public static async Task UseResonatorLever(Player player, InstanceTransfer.UseSkillOnObject use,
        Quests.ObjectRule rule, GlyphQuest.Placement at, QuestObjectTypes.Info info, double requestedAt)
    {
        var instance = player.Instance;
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
                Console.WriteLine($"[gateway] {player.Connection.Remote} ResonatorLever: already used");
                return;
            }
            const string leverType = "Metadata/Terrain/Act4/Area7/Objects/PortalDeviceLever";
            const string deviceType = "Metadata/Terrain/Act4/Area7/Objects/PortalDevice";
            uint? leverId = null, deviceId = null;
            lock (player.QuestObjects)
                foreach (var (id, value) in player.QuestObjects)
                {
                    if (value.Rule.ObjectType == leverType) leverId = id;
                    else if (value.Rule.ObjectType == deviceType) deviceId = id;
                }
            int leverIa = AreaTransitionCatalog.ComponentIndex(leverType, "InteractionAction");
            int leverTr = AreaTransitionCatalog.ComponentIndex(leverType, "Transitionable");
            int deviceTr = AreaTransitionCatalog.ComponentIndex(deviceType, "Transitionable");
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
                    || !PlayerActionCurrent(player, action) || player.Layout.Id != "1_4_7") return;
                await SetQuestFlags(player, ["a5q1-UsedResonator"]);
                committed = true;
            }
            finally
            {
                if (startedSpinUp && !committed && !player.Closed && !player.LeavingArea
                    && ReferenceEquals(player.Instance, instance) && player.Layout.Id == "1_4_7"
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
