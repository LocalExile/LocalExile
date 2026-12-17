using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

internal static class MemoryPetals
{
    const string ObjectPath = "Metadata/MiscellaneousObjects/Memories_of_Zana/Petals";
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
        var state = States.GetOrCreateValue(instance);
        uint[] remove;
        bool place;
        lock (state)
        {
            remove = [.. state.Removing];
            state.Removing.Clear();
            place = !state.Placed && instance.World.Populated;
            if (place) state.Placed = true;
        }
        foreach (uint id in remove)
            await global::Game.SendWorldRemoval(player, id, "remove collected Memory Petal");
        if (!place) return;

        int density = global::Game.MapModsOf(player)?.Get(Stat.MapZanaInfluenceDoodadDensity) ?? 0;
        // Sample existing pack placements, so petals sit on ground the instance already used.
        var cells = player.Area.Monsters.Values.Where(m => m.PackId > 0).Select(m => m.SpawnAnchor)
            .Concat(instance.World.HeldBackMonsters.Where(m => m.PackId > 0).Select(m => (m.X, m.Y)))
            .Distinct().OrderBy(p => p.Y).ThenBy(p => p.X).ToArray();
        int amount = Math.Min(density, cells.Length);
        for (int i = 0; i < amount; i++)
            await Spawn(player, state, player.TakeObjectId(), cells[i * cells.Length / amount]);
    }

    internal static bool Drop(KillContext kill, int gained)
    {
        var player = kill.Player;
        if (!Influenced(player) || player.Instance is not { } instance) return false;
        var state = States.GetOrCreateValue(instance);
        var at = player.Layout.Near(kill.At);
        uint id = player.TakeObjectId();
        kill.Later(() => global::Game.LiveAreaPlayer(player, instance) is { } live
            ? Spawn(live, state, id, at, gained) : Task.CompletedTask);
        return true;
    }

    static async Task Spawn(Player player, PetalState state, uint id, (int X, int Y) at, int amount = 1)
    {
        var pickup = new QuestObject(at.X, at.Y, Components);
        if (!await global::Game.SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, ObjectHash, pickup.Blob()),
                "create Memory Petal", wake: true, awaitBirth: false)) return;
        lock (state)
        {
            state.OnGround.Add(id, at);
            state.Amounts[id] = amount;
        }
    }

    static async Task CollectNearby(Player player, double seconds)
    {
        if (player.PlayerLife == 0 || player.LeavingArea || player.Instance is not { } instance
            || !States.TryGetValue(instance, out var state)) return;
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
        OriginatorPetals.Collect(player, gained);
        foreach (uint id in picked)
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
                await global::Game.SendWorldRemoval(live, id, "remove collected Memory Petal");
            }
        });
    }
}
