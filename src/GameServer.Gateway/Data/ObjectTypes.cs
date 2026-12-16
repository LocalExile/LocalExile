using System.Collections.Frozen;
using System.Collections.Immutable;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Reads of client.db's object_types rows (data/object-types.json from scripts/re/ot_components.py, one row per .ot
/// type; a nested object is flattened into <c>&lt;field&gt;_&lt;key&gt;</c> columns: positioned_blocking, life_corpse_usable),
/// plus runtime <see cref="TypeOverlay"/> registrations owned by <see cref="GameEventOwners"/>.
/// </summary>
public static class ObjectTypes
{
    /// <summary>Runtime metadata overlay for a custom or overridden <c>.ot</c> object type.
    /// <paramref name="Components"/> must contain only server-serialized (wire) components (the first <c>read</c>
    /// components of the <c>.ot</c>), never client-only <c>client { }</c>/<c>.otc</c> components such as
    /// <c>Render</c> or <c>Targetable</c>.</summary>
    public sealed record TypeOverlay(
        string Type,
        IReadOnlyList<string> Components,
        StateMachineData? StateMachine = null,
        int TransitionStates = 2,
        int ObjectSize = 2,
        bool Blocking = false,
        string? Model = null,
        bool Static = false);

    // Client-only .ot/.otc components appended in the client pass (after type+0x80 / read) and never deserialized
    // from the server's 0x2bb blob (client.db object_types components[read:] and Agents/docs/re/components.json).
    static readonly FrozenSet<string> ClientOnlyComponents = new string[]
    {
        "Render", "Targetable", "WorldDescription", "Wheels", "WobblePoint",
        "Counter", "CritterAI", "GlobalAudioParamEvents", "ObjectSpawner", "ProximityTrigger", "ScaleParent",
        "SoundParameterBreach", "SoundParameterDistance", "SoundEmitter", "SoundEvents", "SoundParams",
        "PortalClient", "RenderItem", "AnimationController", "AnimatedRender", "SkinMesh", "FixedMesh",
        "BaseAnimationEvents", "AttachedAnimatedObject", "Hull", "EffectDrivenEvent", "Melee", "AOSet",
        "Locators", "ObjectHiding", "BoneGroups", "ParticleEffects", "TrailsEffects", "VolumetricEffects",
        "DecalEvents", "Lights", "EffectPack", "ScreenShake", "ScreenCapture", "WindEvents", "TimelineParameters",
        "ClientActor", "ClientAnimationController", "ClientAreaTransition", "ClientAttachedAnimatedObject",
        "ClientBeam", "ClientBeamController", "ClientBetrayalChoice", "ClientBreachObject", "ClientChest",
        "ClientDelveLight", "ClientDelveNode", "ClientHeistRewardDisplay", "ClientHideoutDoodad", "ClientHull",
        "ClientItemDisplayCase", "ClientMagnetic", "ClientMelee", "ClientMercenary",
        "ClientMonolith", "ClientNPC", "ClientPlayer", "ClientPointer", "ClientProximityTrigger",
        "ClientSector", "ClientShrine", "ClientWorldItem",
        "ClientInternalActor", "ClientInternalGroundEffect", "ClientInternalPortal",
        "ClientInternalStateMachine", "ClientInternalStats", "ClientInternalTransitionable",
        "ClientInternalTriggerableBlockage",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="component"/> is a client-only <c>.ot</c>/<c>.otc</c> component
    /// (loaded in the client pass after <c>read</c>, never deserialized from the server's 0x2bb blob, e.g.
    /// <c>Render</c> or <c>Targetable</c>).</summary>
    public static bool IsClientOnlyComponent(string component) =>
        !string.IsNullOrEmpty(component) && ClientOnlyComponents.Contains(component);

    internal static void ValidateWireComponents(IReadOnlyList<string> components, string paramName, string label)
    {
        for (int i = 0; i < components.Count; i++)
        {
            string? c = components[i];
            if (string.IsNullOrWhiteSpace(c))
                throw new ArgumentException($"{label} must not contain null or empty component names.", paramName);
            if (c.Length != c.Trim().Length)
                throw new ArgumentException($"{label} must not contain leading or trailing whitespace ('{c}').", paramName);
            if (IsClientOnlyComponent(c))
                throw new ArgumentException(
                    $"{label} must contain only server-serialized (wire) components, not client-only .ot component '{c}' (omit client {{ }} / .otc components such as Render and Targetable).",
                    paramName);
        }
    }

    sealed record RegisteredOverlay(long Id, string Owner, TypeOverlay Overlay);
    sealed record Snapshot(long Revision, Dictionary<string, TypeOverlay> ByType);

    static ImmutableArray<RegisteredOverlay> _overlays = [];
    static long _nextId;
    static long _revision;
    static readonly Lock SnapshotLock = new();
    static Snapshot _snapshot = new(-1, new(StringComparer.Ordinal));

    /// <summary>Advances whenever runtime <see cref="ObjectTypes"/> overlays change.</summary>
    public static long OverlayRevision => Volatile.Read(ref _revision);

    /// <summary>Registers a runtime <see cref="TypeOverlay"/> preserved across <c>/reload</c> and automatically
    /// removed when disposed or when <paramref name="owner"/> unloads via <see cref="GameEventOwners"/>.</summary>
    public static IDisposable RegisterOverlay(string owner, TypeOverlay overlay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentNullException.ThrowIfNull(overlay);
        if (string.IsNullOrWhiteSpace(overlay.Type))
            throw new ArgumentException("ObjectTypes.TypeOverlay.Type must be non-empty.", nameof(overlay));
        ArgumentNullException.ThrowIfNull(overlay.Components);
        string[] snapshot = [.. overlay.Components];
        ValidateWireComponents(snapshot, nameof(overlay), "ObjectTypes.TypeOverlay.Components");
        overlay = overlay with { Components = snapshot };
        long id = Interlocked.Increment(ref _nextId);
        ImmutableInterlocked.Update(ref _overlays, list => list.Add(new(id, owner, overlay)));
        Interlocked.Increment(ref _revision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _overlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _revision);
        }));
    }

    static Dictionary<string, TypeOverlay> CurrentOverlayMap()
    {
        long rev = Volatile.Read(ref _revision);
        var current = Volatile.Read(ref _snapshot);
        if (current.Revision == rev) return current.ByType;
        lock (SnapshotLock)
        {
            rev = Volatile.Read(ref _revision);
            current = _snapshot;
            if (current.Revision == rev) return current.ByType;
            var entries = _overlays;
            var map = new Dictionary<string, TypeOverlay>(entries.Length, StringComparer.Ordinal);
            for (int i = 0; i < entries.Length; i++) map[entries[i].Overlay.Type] = entries[i].Overlay;
            Volatile.Write(ref _snapshot, new Snapshot(rev, map));
            return map;
        }
    }

    /// <summary>Looks up a runtime <see cref="TypeOverlay"/> by exact metadata path, or null when none is registered.</summary>
    public static TypeOverlay? FindOverlay(string type) =>
        _overlays.IsEmpty ? null : CurrentOverlayMap().GetValueOrDefault(type);

    /// <summary>Snapshot of all active runtime <see cref="TypeOverlay"/> registrations.</summary>
    public static IReadOnlyList<TypeOverlay> Overlays =>
        _overlays.IsEmpty ? [] : [.. _overlays.Select(e => e.Overlay)];

    /// <summary>The components the client reads for the type, in order (the first <c>read</c> of its list).</summary>
    public static IReadOnlyList<string> Components(ClientRow type) =>
        [.. type.Texts("components").Take(type.IntOrNull("read") ?? int.MaxValue)];

    /// <summary>A flag the generator writes as a boolean or as the .ot's text ("true"/"false"), or null.</summary>
    public static bool? Flag(ClientRow type, string column) => type.IsNull(column) ? null : type.Get(column) switch
    {
        bool b => b,
        long l => l != 0,
        string s when bool.TryParse(s, out bool b) => b,
        _ => null,
    };

    /// <summary>Bit flags extracted from an object type's common/client .ot StateMachine and GEAL blocks
    /// (client.db <c>object_type_state_meta.flags</c>, object-types v14).</summary>
    [Flags]
    public enum StateFlagCapabilities : byte
    {
        None = 0,
        /// <summary>Type defines a common/client StateMachine handler (<c>on_state_*</c>, <c>create_state_*</c>, etc.).</summary>
        ClientListener = 1,
        /// <summary>Type mutates the state in common/client GEAL (<c>SetStateTo</c>, <c>SetStateFlag</c>, etc.). Never set wire lock bit 0x01.</summary>
        ClientWriter = 2,
        /// <summary>Type calls unconditional <c>DisableRendering()</c> in <c>create_state_&lt;name&gt;_&lt;default&gt;</c> or <c>on_or_create_state_&lt;name&gt;_&lt;default&gt;</c>.</summary>
        DisablesRenderingAtDefault = 4,
    }

    /// <summary>Per-shared-state metadata for an object type (client.db <c>object_type_state_meta</c>).</summary>
    public readonly record struct StateFlagMeta(StateFlagCapabilities Flags, int? EnableValue)
    {
        public bool HasClientListener => (Flags & StateFlagCapabilities.ClientListener) != 0;
        public bool HasClientWriter => (Flags & StateFlagCapabilities.ClientWriter) != 0;
        public bool DisablesRenderingAtDefault => (Flags & StateFlagCapabilities.DisablesRenderingAtDefault) != 0;
    }

    /// <summary>The object_type_shared_states rows by their type's row (<see cref="StateMachine"/>).</summary>
    public static ILookup<long, ClientRow> SharedStates() => ClientTables.TableOrEmpty("object_type_shared_states").By("type");

    /// <summary>The object_type_state_meta rows by their type's row (<see cref="StateMetaFor"/>).</summary>
    public static ILookup<long, ClientRow> StateMeta() => ClientTables.TableOrEmpty("object_type_state_meta").By("type");

    /// <summary>The type's per-shared-state metadata, or null when the type has no rows (or an older client.db lacks the table).</summary>
    public static IReadOnlyDictionary<string, StateFlagMeta>? StateMetaFor(ClientRow type, ILookup<long, ClientRow> stateMeta)
    {
        Dictionary<string, StateFlagMeta>? map = null;
        foreach (var row in stateMeta[type.Index])
        {
            if (row.Text("name") is not { Length: > 0 } name) continue;
            var flags = (StateFlagCapabilities)(row.IntOrNull("flags") ?? 0);
            int? enableValue = row.IntOrNull("enable_value");
            (map ??= [])[name] = new StateFlagMeta(flags, enableValue);
        }
        return map;
    }

    /// <summary>The type's StateMachine defaults (its define_shared_state values and names, its define_shared_timer names),
    /// or null for data generated before them (no shared_timers).</summary>
    public static StateMachineData? StateMachine(ClientRow type, ILookup<long, ClientRow> sharedStates)
    {
        if (type.IsNull("shared_timers")) return null;
        var states = sharedStates[type.Index].ToList();
        var timers = type.Texts("shared_timers");
        return new([.. states.Select(s => s.Int("value"))], timers.Length, [.. states.Select(s => s.Text("name") ?? "")])
            { TimerNames = [.. timers] };
    }

    sealed record WaypointTypes(ClientTable? Table, HashSet<string> Types);
    static WaypointTypes? _waypoints;

    /// <summary>Whether <paramref name="type"/> is the waypoint type or extends it (its .ot chain names it), such as the
    /// Rogue Harbour's Gondolier, <c>Heist/Hub/Objects/DogTraderHub</c>.</summary>
    public static bool IsWaypoint(string type)
    {
        if (type == WaypointObject.MetadataPath) return true;
        var table = ClientTables.TableOrNull("object_types");
        var cached = Volatile.Read(ref _waypoints);
        if (cached is null || !ReferenceEquals(cached.Table, table))
        {
            cached = new(table, table is null ? [] : [.. table.Where(r => r.Texts("chain").Contains(WaypointObject.MetadataPath)).Select(r => r.Text("type")!)]);
            Volatile.Write(ref _waypoints, cached);
        }
        return cached.Types.Contains(type);
    }

    /// <summary>The types by their path (Metadata/...), with each row.</summary>
    public static IEnumerable<(string Type, ClientRow Row)> All() =>
        ClientTables.TableOrEmpty("object_types").Select(r => (r.Text("type")!, r));

    sealed class Undo(Action undo) : IDisposable
    {
        Action? _undo = undo;
        public void Dispose() => Interlocked.Exchange(ref _undo, null)?.Invoke();
    }
}
