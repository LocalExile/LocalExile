using GameServer.Data.Terrain.Generation;

/// <summary>
/// How a Labyrinth room's objects drive each other: the room file's links (RoomFile.Links, Agents/docs/game/
/// labyrinth-trials.md "Room links"), between the placed room objects. An object turned on (a lever pulled, a door
/// opened, gears set turning) passes it on along its links:
/// <list type="bullet">
/// <item><c>next</c> turns the target on (a lever's door and gears, a gear's next gear, a door's next door); turned off
/// (a crank coming back), it turns its <c>next</c> targets off again, but an opened door stays open.</item>
/// <item><c>counter</c> counts it on the target (Counter_Handler, Door_Counter), which turns on once all its counters
/// are on together (<c>Counter_Handler_Any</c>: any one); turned off, it no longer counts. A target once on stays on.</item>
/// <item><c>transition1</c>…<c>4</c>: what a Counter_Handler (or a Switch_Once_Multi) turns on, in that order; a crank
/// (<c>Switch_Reset*</c>) it takes is spent: it stays down.</item>
/// <item><c>disable</c> (a lever: the other of its pair), <c>disable1</c>…<c>3</c> (a door: its levers): the target lever can no
/// longer be used. A lever's numbered one is not followed: EH bottleneck_06's lever 12 has <c>disable3</c> to lever 17 of
/// the same counter, the door's link, which would leave the door shut for good (live).</item>
/// </list>
/// The links of the other kinds (rails, traps) are not followed here.
/// </summary>
public sealed class LabyrinthWiring
{
    public enum Change { On, Off, Disabled, Spent, Armed }

    const string Parts = "Metadata/Terrain/Labyrinth/Objects/Puzzle_Parts/";
    public const string CounterHandler = Parts + "Counter_Handler", AnyCounterHandler = Parts + "Counter_Handler_Any",
        CounterDoor = Parts + "Door_Counter", OnceMultiSwitch = Parts + "Switch_Once_Multi", CrankPrefix = Parts + "Switch_Reset";

    public const string ToggleSwitch = Parts + "Puzzle_Toggle", ToggleSwitchStartOn = Parts + "Puzzle_Toggle_StartOn",
        ToggleDoorClosed = Parts + "Door_Toggle_Closed", ToggleDoorOpen = Parts + "Door_Toggle_Open";

    public const string SequenceStartPlate = Parts + "PressurePlate", SequenceNextPlate = Parts + "PressurePlateEnable";
    public static bool IsSequencePlate(string type) => type is SequenceStartPlate or SequenceNextPlate;

    public static bool IsToggleDoor(string type) => type is ToggleDoorClosed or ToggleDoorOpen;
    public static bool IsToggleSwitch(string type) => type is ToggleSwitch or ToggleSwitchStartOn;
    public static bool IsToggleLink(string name) => name is "toggle1" or "toggle2";

    public static bool IsCrank(string type) => type.StartsWith(CrankPrefix, StringComparison.Ordinal);

    /// <summary>How long a crank stays down before it comes back up: its type's number of seconds
    /// (<c>Switch_Reset_16</c>, <c>_10</c>; our reading of the names), or null for one with none.</summary>
    public static double? CrankSeconds(string type) =>
        IsCrank(type) && type.LastIndexOf('_') is int at && double.TryParse(type[(at + 1)..], out double seconds) ? seconds : null;

    // The objects whose transitionN links fire when they turn on (Switch_Multi's and the plates' mean their states).
    static bool Fires(string type) => type is CounterHandler or AnyCounterHandler or OnceMultiSwitch;

    static bool IsDoor(string type) => type is LabyrinthTrials.Door or CounterDoor or LabyrinthTrials.OpenDoor;

    readonly IReadOnlyList<string> types;
    readonly List<PlacedLink>[] outgoing;
    readonly int[] counters;
    readonly HashSet<int>[] counted;
    readonly bool[] on, disabled, spent, armed;

    public LabyrinthWiring(IReadOnlyList<string> types, IEnumerable<PlacedLink> links, Func<int, bool>? transitioned = null)
    {
        this.types = types;
        outgoing = [.. types.Select(_ => new List<PlacedLink>())];
        counters = new int[types.Count];
        armed = new bool[types.Count];
        counted = [.. types.Select(_ => new HashSet<int>())];
        (on, disabled, spent) = (new bool[types.Count], new bool[types.Count], new bool[types.Count]);
        foreach (var link in links)
        {
            if (link.From < 0 || link.From >= types.Count || link.To < 0 || link.To >= types.Count) continue;
            outgoing[link.From].Add(link);
            if (link.Name == "counter") counters[link.To]++;
        }
        foreach (var list in outgoing) list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        for (int i = 0; i < types.Count; i++)
        {
            if (!IsToggleSwitch(types[i]) && !IsToggleDoor(types[i])) continue;
            on[i] = (types[i] == ToggleSwitchStartOn) ^ (transitioned?.Invoke(i) ?? false);
            if (!on[i]) continue;
            foreach (var link in outgoing[i])
                if (link.Name == "counter") counted[link.To].Add(i);
        }
    }

    /// <summary>Whether the object has links this wiring follows (else the trials' own rules drive it).</summary>
    public bool Wired(int index) => outgoing[index].Any(l => Followed(l.Name)) || counters[index] > 0;

    static bool Followed(string name) => IsToggleLink(name) || name is "next" or "counter" || name.StartsWith("transition", StringComparison.Ordinal)
        || name.StartsWith("disable", StringComparison.Ordinal);

    public bool CanFlip(int index) => IsToggleSwitch(types[index])
        || types[index] == LabyrinthTrials.MultiSwitch && outgoing[index].Any(l => IsToggleLink(l.Name));

    public List<(int Index, Change Change)> Flip(int index)
    {
        var changes = new List<(int, Change)>();
        if (disabled[index] || !CanFlip(index)) return changes;
        var affectedCounters = new HashSet<int>();
        foreach (int target in outgoing[index].Where(l => IsToggleLink(l.Name)).Select(l => l.To).Prepend(index).Distinct())
        {
            on[target] = !on[target];
            changes.Add((target, on[target] ? Change.On : Change.Off));
            foreach (var link in outgoing[target])
            {
                if (link.Name != "counter") continue;
                if (on[target]) counted[link.To].Add(target);
                else counted[link.To].Remove(target);
                affectedCounters.Add(link.To);
            }
        }
        // One flip can both add and remove inputs to the same gate. Test the result of the whole move.
        foreach (int target in affectedCounters)
            if (counted[target].Count >= counters[target] || types[target] == AnyCounterHandler && counted[target].Count > 0)
                TurnOn(target, changes);
        return changes;
    }

    public bool IsArmed(int index) => armed[index];

    public bool CanPress(int index) => !on[index]
        && (types[index] == SequenceStartPlate || types[index] == SequenceNextPlate && armed[index]);

    public bool IsOn(int index) => on[index];
    public bool IsDisabled(int index) => disabled[index];
    public bool IsSpent(int index) => spent[index];

    /// <summary>Turns the object on or off and passes it on; the changes in the order they happen (the object's own
    /// first), none when it already was so, or is a spent crank.</summary>
    public List<(int Index, Change Change)> Turn(int index, bool turnOn)
    {
        var changes = new List<(int, Change)>();
        if (turnOn) TurnOn(index, changes); else TurnOff(index, changes);
        return changes;
    }

    void TurnOn(int index, List<(int, Change)> changes)
    {
        if (on[index]) return;
        on[index] = true;
        changes.Add((index, Change.On));
        foreach (var link in outgoing[index])
            switch (link.Name)
            {
                case "next":
                    if (types[link.To] == SequenceNextPlate)
                    {
                        if (!armed[link.To] && !on[link.To])
                        {
                            armed[link.To] = true;
                            changes.Add((link.To, Change.Armed));
                        }
                    }
                    else TurnOn(link.To, changes);
                    break;
                case "counter":
                    if (counted[link.To].Add(index) && (types[link.To] == AnyCounterHandler || counted[link.To].Count >= counters[link.To]))
                        TurnOn(link.To, changes);
                    break;
                case var name when name.StartsWith("transition", StringComparison.Ordinal) && Fires(types[index]):
                    if (IsCrank(types[link.To]))
                    {
                        if (!spent[link.To]) { spent[link.To] = true; changes.Add((link.To, Change.Spent)); }
                    }
                    else TurnOn(link.To, changes);
                    break;
                case var name when name.StartsWith("disable", StringComparison.Ordinal):
                    if ((name == "disable" || IsDoor(types[index])) && !disabled[link.To] && !on[link.To])
                    {
                        disabled[link.To] = true;
                        changes.Add((link.To, Change.Disabled));
                    }
                    break;
            }
    }

    void TurnOff(int index, List<(int, Change)> changes)
    {
        if (!on[index] || spent[index] || IsDoor(types[index]) || types[index] is CounterHandler or AnyCounterHandler) return;
        on[index] = false;
        changes.Add((index, Change.Off));
        foreach (var link in outgoing[index])
            if (link.Name == "next") TurnOff(link.To, changes);
            else if (link.Name == "counter") counted[link.To].Remove(index);
    }
}
