using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;

/// <summary>
/// The memory an Originator boss's room opens on (<c>MapAtlasMemoryBoss{1,2}/Rooms/arena.arm</c>): the room's
/// server-only objects and the cinematic that turns Valdo into the Incarnation.
/// <list type="bullet">
/// <item>the room's props, every line of type <c>Objects/Doodad_Dissolve</c> with its own model; its
/// <c>Transitionable</c> transition is <c>DisableRendering()</c> and its <c>disolve_epk</c> breaks it into particles;</item>
/// <item>Valdo (<c>TheShaperSynthesis.ao</c>), young Zana (<c>SynthesisZanaChild_NoRing.ao</c>), a candle (the Moment of
/// Trauma only) and the floating Zana, all <c>server_only</c>;</item>
/// <item>the cinematic: Valdo and young Zana play the memory's <c>boss_cine_0N</c>; Valdo's clip has its
/// <c>transform</c> event (<see cref="MemoryScene.TransformSeconds"/>), when the boss (created at <c>render = 1</c>)
/// is shown and the room dissolves.</item>
/// </list>
/// </summary>
sealed class MemoryArena(MemoryScene scene)
{
    readonly List<uint> props = [];
    /// <summary>Objects that dissolve through their own <c>dissolve</c> state (the Moment of Reverence's crowd and
    /// railings), with their type.</summary>
    readonly List<(uint Id, string Type)> stateProps = [];
    uint valdo, zana, candle, floating;
    /// <summary>The objects that speak the memory's lines (0 when not created); a line played at its object is heard
    /// from there, as the live client plays it, instead of globally.</summary>
    internal uint Valdo => valdo;
    internal uint YoungZana => zana;
    /// <summary>The floating Zana, who stays through the fight and calls out.</summary>
    internal uint FloatingZana => floating;
    internal bool Placed { get; private set; }
    internal MemoryScene Scene => scene;

    internal bool IsArena(Player player) => player.Layout.Id == scene.Area || player.Layout.Id == scene.UberArea;

    /// <summary>Creates the room's objects once per fight, Valdo and young Zana in their idle poses.</summary>
    internal async Task Place(Player player)
    {
        if (Placed) return;
        Placed = true;
        foreach (var o in player.Layout.Level?.RoomObjects ?? [])
        {
            if (o.Type == scene.DissolveType) { if (await Spawn(player, o) is var piece and not 0) props.Add(piece); }
            else if (scene.StateDissolveTypes.Contains(o.Type)) { if (await Spawn(player, o) is var piece and not 0) stateProps.Add((piece, o.Type)); }
            else if (o.Type == scene.ValdoType) { ValdoAt = (o.X, o.Y); ValdoFacing = o.Rotation; valdo = await Spawn(player, o); }
            else if (o.Type == scene.ZanaType) zana = await Spawn(player, o);
            else if (scene.CandleType is { } candleType && o.Type == candleType) candle = await Spawn(player, o);
            else if (o.Type == scene.FloatingZanaType) floating = await Spawn(player, o);
        }
        await Animate(player, valdo, scene.ValdoIdle);
        await Animate(player, zana, scene.ZanaIdle);
        Console.WriteLine($"[gateway] {player.Connection.Remote} {scene.Area} memory: {props.Count + stateProps.Count} props, valdo 0x{valdo:x}, "
            + $"young zana 0x{zana:x}, candle 0x{candle:x}, floating zana 0x{floating:x}");
    }

    /// <summary>The cinematic's start: Valdo, young Zana (and the candle) play their clips. Not the boss: a 0x1b2 clip on
    /// its Animated component held the actor in that pose afterwards, so it played none of its skill clips (live
    /// 2026-12-02); it plays its own cinematic as its stance's ChangeToStance1 action.</summary>
    internal async Task Cine(Player player)
    {
        await Animate(player, valdo, scene.ValdoCine);
        await Animate(player, zana, scene.ZanaCine);
        if (scene.CandleCine is { } candleCine) await Animate(player, candle, candleCine);
    }

    /// <summary>The <c>transform</c> moment: the room's props break into particles and Valdo leaves.</summary>
    internal async Task Transform(Player player)
    {
        // Doodad_Dissolve.ot's client function: DisintegrateDoodads(line.pet, disintegrate_doodads.epk) toward the boss.
        // S→C 0x285 calls it as a server script's CallOnClient would.
        foreach (uint piece in props)
            await SendWorldRecord(player, piece, InstanceEntities.CallFunction(piece, "disolve_epk"), null);
        // FemaleCivilian/MaleCivilian.ot: on dissolve 1 each one waits by its distance to the boss, breaks into petals
        // (disintegrate_petals.epk) and deletes itself; RailingDissolve.ot plays disintegrate_doodads.epk.
        foreach (var (piece, type) in stateProps)
            if (Machine(type)?.Set("dissolve", 1) is { } dissolved)
                await SendWorldRecord(player, piece, InstanceEntities.StateMachineUpdate(piece, ComponentIndex(type, "StateMachine"), dissolved), null);
        if (valdo != 0) { await SendWorldRemoval(player, valdo, $"0x02bd Valdo 0x{valdo:x} became the Incarnation"); valdo = 0; }
    }

    /// <summary>After the cinematic: the dissolved props transition (stop rendering) and go, and young Zana and the
    /// candle go.</summary>
    internal async Task Clear(Player player, bool all = false)
    {
        foreach (uint piece in props)
            await SendWorldRecord(player, piece, InstanceEntities.TransitionableUpdate(piece, ComponentIndex(scene.DissolveType!, "Transitionable"), 1), null);
        foreach (uint piece in props) await SendWorldRemoval(player, piece);
        props.Clear();
        foreach (var (piece, _) in stateProps) await SendWorldRemoval(player, piece);
        stateProps.Clear();
        foreach (uint id in new[] { zana, candle, all ? floating : 0, all ? valdo : 0 })
            if (id != 0) await SendWorldRemoval(player, id);
        zana = candle = 0;
        if (all) floating = valdo = 0;
    }

    /// <summary>Sets one shared state of a server-only object of <paramref name="type"/> (its StateMachine's defaults
    /// with that state).</summary>
    internal static Task SetState(Player player, uint id, string type, string state, int value) =>
        Machine(type)?.Set(state, value) is { } machine
            ? SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, ComponentIndex(type, "StateMachine"), machine), null)
            : Task.CompletedTask;

    /// <summary>Valdo's room line (null before <see cref="Place"/>).</summary>
    internal (int X, int Y)? ValdoAt { get; private set; }

    /// <summary>Valdo's facing (his room line's angle, radians): the cinematic clips move their models from it, so the
    /// Incarnation's plays from it too.</summary>
    internal float ValdoFacing { get; private set; }

    /// <summary>Where the room places objects of <paramref name="type"/> (markers the boss's skills read).</summary>
    internal static IEnumerable<PlacedTileObject> Points(Player player, string type) =>
        (player.Layout.Level?.RoomObjects ?? []).Where(o => o.Type == type);

    static Task Animate(Player player, uint id, uint clip) =>
        id == 0 ? Task.CompletedTask : SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, clip, 1f), null);

    static byte ComponentIndex(string type, string component) =>
        (byte)Math.Max(0, QuestObjectTypes.Find(type)?.Components.ToList().IndexOf(component) ?? 0);

    /// <summary>The type's StateMachine with its defaults, or null without one.</summary>
    static StateMachineData? Machine(string type) =>
        ObjectTypes.All().Where(t => t.Type == type).Select(t => ObjectTypes.StateMachine(t.Row, ObjectTypes.SharedStates())).FirstOrDefault();

    /// <summary>A server-only object at its room line: the type's components, its StateMachine's defaults (with
    /// <paramref name="states"/> applied), and the line's model, rotation, height and scale. 0 when the server cannot
    /// write it.</summary>
    internal static async Task<uint> Spawn(Player player, PlacedTileObject at, IReadOnlyList<(string Name, int Value)>? states = null)
    {
        var info = QuestObjectTypes.Find(at.Type);
        if (info?.Components is not { Count: > 0 } components) return 0;
        var machine = components.Contains("StateMachine") ? Machine(at.Type) : null;
        if (machine is not null)
            foreach (var (name, value) in states ?? []) machine = machine.Set(name, value);
        if (!QuestObject.CanSerialize(components, machine is not null)) return 0;
        string? model = string.IsNullOrEmpty(at.Model) || string.Equals(at.Model, info.AnimatedModel, StringComparison.OrdinalIgnoreCase)
            ? null : at.Model;
        uint id = player.TakeObjectId();
        var blob = new QuestObject(at.X, at.Y, components, at.Rotation, float.IsNaN(at.Z) ? null : at.Z, model)
        {
            StateMachine = machine,
            Scale = at.Scale > 0f && !float.IsNaN(at.Scale) ? at.Scale : 1f,
        }.Blob();
        if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(at.Type), blob), null))
            return 0;
        await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), null);
        return id;
    }

    /// <summary>
    /// The Moment of Reverence's arrival: in front of the arena's entrance, in its corridor. The level also holds the
    /// Memory Tear room (<c>MemoryTear.arm</c>, where Eagon and Zana talk once Dread is beaten), and the generic
    /// entrance pick prefers its <c>default</c> point to the arena's: the portal dropped the player in that empty room
    /// (live 2026-12-10). The entrance is the arena room's gate within the area (<c>teleport3disabled-Arena</c>, the
    /// <c>generic_cylinder</c> at the corridor's end); the player stands on its far side from where it leads.
    /// </summary>
    internal static void ConfigureArrival(Player player)
    {
        var scene = MemoryScene.Reverence;
        if (player.ArriveAt is not null || (player.Layout.Id != scene.Area && player.Layout.Id != scene.UberArea)) return;
        var gate = player.Layout.AreaTransitions.Select(t => t.Transition).FirstOrDefault(t => t.LayoutDisabled && t.TeleportTo is not null);
        if (gate?.TeleportTo is not { } inside) return;
        double dx = gate.GridX - inside.X, dy = gate.GridY - inside.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return;
        var (x, y) = player.Layout.Near(((int)Math.Round(gate.GridX + dx / length * 10), (int)Math.Round(gate.GridY + dy / length * 10)));
        player.Use(player.Layout with { SpawnX = x, SpawnY = y });
        Console.WriteLine($"[memory] {player.Connection.Remote} Moment of Reverence arrival ({x}, {y}), before the arena gate at ({gate.GridX}, {gate.GridY})");
    }
}

/// <summary>One memory's room and cinematic: its object types, the rig clips its figures play (indices in their .ast)
/// and Valdo's <c>transform</c> event.</summary>
sealed record MemoryScene(string Area, string UberArea, string? DissolveType, string ValdoType, string ZanaType,
    string FloatingZanaType, string? CandleType, uint ValdoCine, uint ValdoIdle, uint ZanaCine, uint ZanaIdle, uint? CandleCine,
    double TransformSeconds)
{
    /// <summary>Types that dissolve through their own <c>dissolve</c> state at the transform.</summary>
    internal IReadOnlyList<string> StateDissolveTypes { get; init; } = [];

    /// <summary>The Moment of Trauma (<c>MapAtlasMemoryBoss1</c>): Valdo <c>boss_cine_01</c> (5, idle
    /// <c>boss_cine_idle_01</c> 8, transform 5.3 s), young Zana <c>boss_cine_01</c> (0, idle 3), the candle 0.</summary>
    internal static readonly MemoryScene Trauma = new("MapWorldsMemoryBoss1", "MapWorldsMemoryBoss1_Uber",
        "Metadata/Terrain/EndGame/MapAtlasMemoryBoss1/Objects/Doodad_Dissolve",
        "Metadata/Monsters/AtlasMemories/AngerBoss/NPC/Valdo", "Metadata/Monsters/AtlasMemories/AngerBoss/NPC/ChildZana",
        "Metadata/Monsters/AtlasMemories/AngerBoss/NPC/FloatingZana", "Metadata/Monsters/AtlasMemories/AngerBoss/NPC/Candle",
        5, 8, 0, 3, 0, 5.3);

    /// <summary>The Moment of Reverence (<c>MapAtlasMemoryBoss3</c>): Valdo's speech to the crowd. Valdo
    /// <c>boss_cine_03</c> (7, idle <c>boss_cine_idle_03</c> 10 in YoungShaper's rig.amd), young Zana
    /// <c>boss_cine_03</c> (2, idle 5); no candle. Its room has no <c>Doodad_Dissolve</c>: the crowd (25 FemaleCivilian,
    /// 13 MaleCivilian) and two railings dissolve through their <c>dissolve</c> state at the boss clip's
    /// <c>dissolve</c> event (7.19 s of <c>boss_cine_03</c>, SpectacularDemonBoss.ao), which is the transform here:
    /// this Valdo has no <c>transform</c> event.</summary>
    internal static readonly MemoryScene Reverence = new("MapWorldsMemoryBoss3", "MapWorldsMemoryBoss3_Uber", null,
        "Metadata/Monsters/AtlasMemories/BenevolenceBoss/NPC/Valdo", "Metadata/Monsters/AtlasMemories/BenevolenceBoss/NPC/ChildZana",
        "Metadata/Monsters/AtlasMemories/BenevolenceBoss/NPC/FloatingZana", null,
        7, 10, 2, 5, null, 7.19)
    {
        StateDissolveTypes =
        [
            "Metadata/Monsters/AtlasMemories/BenevolenceBoss/NPC/FemaleCivilian",
            "Metadata/Monsters/AtlasMemories/BenevolenceBoss/NPC/MaleCivilian",
            "Metadata/Monsters/AtlasMemories/BenevolenceBoss/NPC/RailingDissolve",
        ],
        // Valdo and young Zana stand on mapboss1 (304, 276) at the foot of the stairs: boss_cine_03 carries Valdo to
        // the pulpit on the dais and Zana onto the stairs. Moved there themselves, they were drawn past the dais, out
        // of the room (live 2026-12-03).
    };
}
