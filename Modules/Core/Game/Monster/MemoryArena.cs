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
    uint valdo, zana, candle, floating;
    /// <summary>The objects that speak the memory's lines (0 when not created); a line played at its object is heard
    /// from there, as the live client plays it, instead of globally.</summary>
    internal uint Valdo => valdo;
    internal uint YoungZana => zana;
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
            else if (o.Type == scene.ValdoType) valdo = await Spawn(player, o);
            else if (o.Type == scene.ZanaType) zana = await Spawn(player, o);
            else if (scene.CandleType is { } candleType && o.Type == candleType) candle = await Spawn(player, o);
            else if (o.Type == scene.FloatingZanaType) floating = await Spawn(player, o);
        }
        await Animate(player, valdo, scene.ValdoIdle);
        await Animate(player, zana, scene.ZanaIdle);
        Console.WriteLine($"[gateway] {player.Connection.Remote} {scene.Area} memory: {props.Count} props, valdo 0x{valdo:x}, "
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
        if (valdo != 0) { await SendWorldRemoval(player, valdo, $"0x02bd Valdo 0x{valdo:x} became the Incarnation"); valdo = 0; }
    }

    /// <summary>After the cinematic: the dissolved props transition (stop rendering) and go, and young Zana and the
    /// candle go.</summary>
    internal async Task Clear(Player player, bool all = false)
    {
        foreach (uint piece in props)
            await SendWorldRecord(player, piece, InstanceEntities.TransitionableUpdate(piece, TransitionIndex(scene.DissolveType), 1), null);
        foreach (uint piece in props) await SendWorldRemoval(player, piece);
        props.Clear();
        foreach (uint id in new[] { zana, candle, all ? floating : 0, all ? valdo : 0 })
            if (id != 0) await SendWorldRemoval(player, id);
        zana = candle = 0;
        if (all) floating = valdo = 0;
    }

    /// <summary>Where the room places objects of <paramref name="type"/> (markers the boss's skills read).</summary>
    internal static IEnumerable<PlacedTileObject> Points(Player player, string type) =>
        (player.Layout.Level?.RoomObjects ?? []).Where(o => o.Type == type);

    static Task Animate(Player player, uint id, uint clip) =>
        id == 0 ? Task.CompletedTask : SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, clip, 1f), null);

    static byte TransitionIndex(string type) =>
        (byte)Math.Max(0, QuestObjectTypes.Find(type)?.Components.ToList().IndexOf("Transitionable") ?? 0);

    /// <summary>A server-only object at its room line: the type's components, its StateMachine's defaults (with
    /// <paramref name="states"/> applied), and the line's model, rotation, height and scale. 0 when the server cannot
    /// write it.</summary>
    internal static async Task<uint> Spawn(Player player, PlacedTileObject at, IReadOnlyList<(string Name, int Value)>? states = null)
    {
        var info = QuestObjectTypes.Find(at.Type);
        if (info?.Components is not { Count: > 0 } components) return 0;
        var machine = components.Contains("StateMachine")
            ? ObjectTypes.All().Where(t => t.Type == at.Type).Select(t => ObjectTypes.StateMachine(t.Row, ObjectTypes.SharedStates())).FirstOrDefault()
            : null;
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
}

/// <summary>One memory's room and cinematic: its object types, the rig clips its figures play (indices in their .ast)
/// and Valdo's <c>transform</c> event.</summary>
sealed record MemoryScene(string Area, string UberArea, string DissolveType, string ValdoType, string ZanaType,
    string FloatingZanaType, string? CandleType, uint ValdoCine, uint ValdoIdle, uint ZanaCine, uint ZanaIdle, uint? CandleCine,
    double TransformSeconds)
{
    /// <summary>The Moment of Trauma (<c>MapAtlasMemoryBoss1</c>): Valdo <c>boss_cine_01</c> (5, idle
    /// <c>boss_cine_idle_01</c> 8, transform 5.3 s), young Zana <c>boss_cine_01</c> (0, idle 3), the candle 0.</summary>
    internal static readonly MemoryScene Trauma = new("MapWorldsMemoryBoss1", "MapWorldsMemoryBoss1_Uber",
        "Metadata/Terrain/EndGame/MapAtlasMemoryBoss1/Objects/Doodad_Dissolve",
        "Metadata/Monsters/AtlasMemories/AngerBoss/NPC/Valdo", "Metadata/Monsters/AtlasMemories/AngerBoss/NPC/ChildZana",
        "Metadata/Monsters/AtlasMemories/AngerBoss/NPC/FloatingZana", "Metadata/Monsters/AtlasMemories/AngerBoss/NPC/Candle",
        5, 8, 0, 3, 0, 5.3);
}
