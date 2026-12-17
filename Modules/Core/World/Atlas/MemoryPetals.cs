using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

internal static class MemoryPetals
{
    const string ObjectPath = "Metadata/MiscellaneousObjects/Memories_of_Zana/Petals";
    const string SaveKey = "MemoryPetals.State";
    static readonly string[] Components = ["Positioned", "BaseEvents", "Animated", "Transitionable", "LimitedLifespan"];
    static readonly uint ObjectHash = InstanceEntities.ObjectTypeHash(ObjectPath);
    static readonly ConditionalWeakTable<InstanceState, PetalState> States = new();

    sealed class PetalState
    {
        public bool Placed;
        public readonly Dictionary<uint, (int X, int Y)> OnGround = [];
        public readonly HashSet<uint> Removing = [];
        public readonly Dictionary<uint, int> Amounts = [];
    }

    sealed record SavedPetal(uint Id, int X, int Y, int Amount);
    sealed record SavedPetals(bool Placed, SavedPetal[] Ground, uint[] Removing);

    static PetalState StateOf(InstanceState instance)
    {
        if (States.TryGetValue(instance, out var state)) return state;
        state = States.GetOrCreateValue(instance);
        if (!instance.ContentState.TryGetValue(SaveKey, out var text)) return state;
        try
        {
            if (JsonSerializer.Deserialize<SavedPetals>(text) is not { } saved) return state;
            state.Placed = saved.Placed;
            foreach (var p in saved.Ground)
            {
                state.OnGround[p.Id] = (p.X, p.Y);
                state.Amounts[p.Id] = p.Amount;
            }
            foreach (uint id in saved.Removing) state.Removing.Add(id);
        }
        catch (JsonException) { }
        return state;
    }

    static void Save(InstanceState instance, PetalState state)
    {
        SavedPetals snapshot;
        lock (state)
            snapshot = new(state.Placed,
                [.. state.OnGround.Select(p => new SavedPetal(p.Key, p.Value.X, p.Value.Y, state.Amounts.GetValueOrDefault(p.Key, 1)))],
                [.. state.Removing]);
        instance.ContentState[SaveKey] = JsonSerializer.Serialize(snapshot);
    }

    internal static void Register(string owner)
    {
        GameEvents.PlayerEntered.Add(owner, Enter);
        GameEvents.AreaTick.Add(owner, player => Influenced(player) ? CollectNearby : null);
    }

    static bool Influenced(Player player) =>
        global::Game.MapRunOf(player) is { Atlas: true, Area.UsesAtlas: true } run && run.Mods.Get(Stat.MapZanaInfluence) > 0;

    static async Task Enter(Player player)
    {
        if (!Influenced(player) || player.Instance is not { } instance) return;
        var state = StateOf(instance);
        uint[] remove;
        bool place;
        lock (state)
        {
            remove = [.. state.Removing];
            state.Removing.Clear();
            place = !state.Placed && instance.World.Populated;
            if (place) state.Placed = true;
        }
        if (remove.Length > 0)
            Save(instance, state);
        foreach (uint id in remove)
            await global::Game.SendWorldRemoval(player, id, "remove collected Memory Petal");
        if (!place) return;
        Save(instance, state);

        int density = global::Game.MapModsOf(player)?.Get(Stat.MapZanaInfluenceDoodadDensity) ?? 0;
        // Sample existing pack placements, so petals sit on ground the instance already used.
        var cells = player.Area.Monsters.Values.Where(m => m.PackId > 0).Select(m => m.SpawnAnchor)
            .Concat(instance.World.HeldBackMonsters.Where(m => m.PackId > 0).Select(m => (m.X, m.Y)))
            .Distinct().OrderBy(p => p.Y).ThenBy(p => p.X).ToArray();
        int amount = Math.Min(density, cells.Length);
        for (int i = 0; i < amount; i++)
            await Spawn(player, instance, state, player.TakeObjectId(), cells[i * cells.Length / amount]);
    }

    internal static bool Drop(KillContext kill, int gained)
    {
        var player = kill.Player;
        if (!Influenced(player) || player.Instance is not { } instance) return false;
        var state = StateOf(instance);
        var at = player.Layout.Near(kill.At);
        uint id = player.TakeObjectId();
        kill.Later(() => global::Game.LiveAreaPlayer(player, instance) is { } live
            ? Spawn(live, instance, state, id, at, gained) : Task.CompletedTask);
        return true;
    }

    static async Task Spawn(Player player, InstanceState instance, PetalState state, uint id, (int X, int Y) at, int amount = 1)
    {
        var pickup = new QuestObject(at.X, at.Y, Components);
        if (!await global::Game.SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, ObjectHash, pickup.Blob()),
                "create Memory Petal", wake: true, awaitBirth: false)) return;
        lock (state)
        {
            state.OnGround.Add(id, at);
            state.Amounts[id] = amount;
        }
        Save(instance, state);
    }

    static async Task CollectNearby(Player player, double seconds)
    {
        if (player.PlayerLife == 0 || player.LeavingArea || player.Instance is not { } instance) return;
        if (!States.TryGetValue(instance, out var state) && !instance.ContentState.ContainsKey(SaveKey)) return;
        state = StateOf(instance);
        var here = player.Walk.Position(global::Game.AreaTime(player));
        int gained = 0;
        uint[] picked;
        lock (state)
        {
            picked = state.OnGround.Where(p => PlayerWalk.InWalkUpRange(here, p.Value, 1)).Select(p => p.Key).ToArray();
            if (picked.Length == 0) return;
            foreach (uint id in picked)
            {
                state.OnGround.Remove(id);
                if (state.Amounts.Remove(id, out int amount)) gained += amount;
                state.Removing.Add(id);
            }
        }
        Save(instance, state);
        OriginatorPetals.Collect(player, gained);
        foreach (uint id in picked)
            // Petals.ot omits num_states (the client defaults to 2), and the client starts a Transitionable at state 1;
            // state 2 is its valid transition (PlayAnimation end_01). The delayed world removal still retires the object.
            await global::Game.SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 3, 2), "collect Memory Petal");
        global::Game.SendAfter(player, 0.5, async () =>
        {
            if (global::Game.LiveAreaPlayer(player, instance) is not { } live) return;
            foreach (uint id in picked)
            {
                lock (state)
                {
                    if (!state.Removing.Remove(id)) continue;
                }
                Save(instance, state);
                await global::Game.SendWorldRemoval(live, id, "remove collected Memory Petal");
            }
        });
    }
}
