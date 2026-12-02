using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Deepwater;

/// <summary>The client Functions (S→C 0x285, <see cref="InstanceEntities.CallFunction"/>: a server script's
/// <c>CallOnClient</c>) and the shared StateMachine timers the module drives. A call goes out only for a function read in
/// that object type's <c>client { Functions { } }</c> block (3.29.3c .ot files, listed below) on a type whose components
/// include Functions, and a timer only when the type declares it (<see cref="StateMachineData.IndexOfTimer"/>); anything
/// else is logged once and the caller keeps its previous behaviour.</summary>
internal static class DeepwaterClientCalls
{
    /// <summary>The module's log (set at load).</summary>
    internal static Action<string> Log = static _ => { };

    // The client Functions entries read in each type's .ot (client block only: the shared Functions block, e.g. the eel's
    // fix_orientation, is the server's own and has no 0x285).
    static readonly Dictionary<string, string[]> Declared = new(StringComparer.Ordinal)
    {
        // valerietutorial.ot
        [DeepwaterProgression.ValerieTutorial] = ["FirstWildCallout", "ChartCallout", "ClimbInCallout"],
        // valerie.ot
        [DeepwaterProgression.Valerie] = ["ClimbInCallout"],
        // valeriebelowdeckcraftingtutorial.ot
        [DeepwaterProgression.ValerieCraftingTutorial] = ["ValVesperCallout"],
        // vespercrafting.ot
        [DeepwaterProgression.VesperCrafting] = ["weak_dialogue", "VesperCallout_Full"],
        // terrain/leagues/deepwater/objects/lantern.ot
        [DeepwaterConstants.Lantern] = ["LanternDialogueFirst", "LanternDialogueSecond", "LanternDialogueThird",
            "LanternDialogueSubsequent", "LanternShrinkDialogue", "LanternShrinkDialogueSubsequent"],
        // monsters/leaguedeepwater/deepwaterboss/deepwatereelboss.ot (Cressie)
        [EelBossType] = ["decouple_rider", "eel_dive", "death2"],
        // monsters/skeletons/skeletonbossemergedeepwater.ot (the Allflame Fairgraves)
        [FairgravesType] = ["music_start", "music_fight"],
    };

    public const string EelBossType = "Metadata/Monsters/LeagueDeepwater/DeepwaterBoss/DeepwaterEelBoss";
    public const string FairgravesType = "Metadata/Monsters/Skeletons/SkeletonBossEmergeDeepwater";

    // The declared types whose client data has a Functions component (resolved at load).
    static HashSet<string> WithFunctions = [];
    static readonly HashSet<string> Warned = [];

    public static void LoadGameData()
    {
        var with = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (type, row) in ObjectTypes.All())
            if (Declared.ContainsKey(type) && ObjectTypes.Components(row).Contains("Functions")) with.Add(type);
        WithFunctions = with;
    }

    static void WarnOnce(string key, string message)
    {
        lock (Warned)
            if (!Warned.Add(key)) return;
        Log(message);
    }

    /// <summary>Whether <paramref name="function"/> may be called on an object of <paramref name="type"/>; logs once when not.</summary>
    public static bool Has(string type, string function)
    {
        if (Declared.TryGetValue(type, out var names) && Array.IndexOf(names, function) >= 0 && WithFunctions.Contains(type)) return true;
        WarnOnce(type + "|" + function, $"Allflame: client function {function} is not known on {type}; the server keeps its own fallback");
        return false;
    }

    /// <summary>A copy of <paramref name="states"/> with the shared timer <paramref name="timer"/> running for
    /// <paramref name="seconds"/>, or the states unchanged (logged once) when <paramref name="type"/> does not declare it.</summary>
    public static StateMachineData WithTimer(StateMachineData states, string type, string timer, float seconds)
    {
        if (states.IndexOfTimer(timer) >= 0) return states.SetTimer(timer, seconds);
        WarnOnce(type + "|timer|" + timer, $"Allflame: {type} declares no shared timer {timer}; it is not started");
        return states;
    }

    /// <summary>Calls a client Function on an object only <paramref name="player"/> has (a deck NPC of theirs, a lantern of
    /// their run), to that player alone and never kept for a later client of the area. False when nothing was sent (the
    /// function unknown on the type, no object, or the player leaving), so the caller can fall back.</summary>
    public static async Task<bool> CallPrivately(Player player, uint id, string type, string function, string label, params FunctionArg[] args)
    {
        if (id == 0 || player.Closed || player.LeavingArea || !Has(type, function)) return false;
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            await global::Game.SendWorldRecord(PlayerOf(player), id, InstanceEntities.CallFunction(id, function, args),
                $"0x0285 {label} 0x{id:x} calls {function}");
        }
        finally { Program.ViewOf.Value = previous; }
        return true;
    }

    /// <summary>Calls a client Function on a monster of the area (a boss) for every client in it: once into a shared
    /// frame, else to each member. False when nothing was sent (the function unknown on its type, the monster gone).</summary>
    public static async Task<bool> CallOnMonster(Player player, uint id, string type, string function, string label, params FunctionArg[] args)
    {
        if (id == 0 || player.Closed || !player.Area.Monsters.TryGetValue(id, out var m) || m.Variety?.BaseType != type
            || !Has(type, function)) return false;
        var bytes = InstanceEntities.CallFunction(id, function, args);
        string log = $"0x0285 {label} 0x{id:x} calls {function}";
        if (player.Area.Owned && player.Connection.WorldOutput.Started)
        {
            await global::Game.SendWorldRecord(player, id, bytes, log);
            return true;
        }
        await global::Game.SendToAreaMembers(
            DeepwaterLoot.Members(player).Where(m => !m.Closed && !m.LeavingArea),
            member => global::Game.SendWorldRecord(member, id, bytes, log));
        return true;
    }
}
