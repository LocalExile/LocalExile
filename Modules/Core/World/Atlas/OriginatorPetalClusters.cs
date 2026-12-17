using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

internal static class OriginatorPetalClusters
{
    const string Path = "Metadata/MiscellaneousObjects/Memories_of_Zana/PetalDoodad";
    const string Cluster = "Atlas.OriginatorPetalCluster";
    // shortcut: use a 1% map roll until the retail cluster frequency can be sampled.
    const int ChancePercent = 1;

    internal static void Register(string owner) =>
        GameEvents.AreaTick.Add(owner, player =>
            global::Game.MapRunOf(player) is { Atlas: true, Area.Tier: >= 3 and <= 16 } run
            && run.Mods.MapRarity != ItemRarity.Unique && run.Mods.Get(Stat.MapZanaInfluence) == 0
            && AtlasProgress.OfArea(run.Area.Id) is { IsNormalMap: true, RequiresSpecificItem: false }
                ? (p, _) => Tick(p, run.Area.Tier, run.Area.Level)
                : null);

    static async Task Tick(Player player, int tier, int level)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Instance is not { } instance
            || Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        var content = instance.ContentState;
        if (!content.TryGetValue(Cluster, out string? active))
        {
            if (instance.World.Populated && content.TryAdd(Cluster, "")
                && global::Game.AreaRng(player).Next(100) < ChancePercent)
                await Spawn(player, instance);
            return;
        }
        if (active.Length == 0) return;
        var fields = active.Split(',');
        if (fields.Length != 3 || !uint.TryParse(fields[0], out uint id)
            || !int.TryParse(fields[1], out int x) || !int.TryParse(fields[2], out int y)
            || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(global::Game.AreaTime(player)), (x, y), 1)
            || DropsFor(player).OriginatorMapAtTier(tier, level, global::Game.AreaRng(player)) is not { } drop
            || !content.TryUpdate(Cluster, "", active)) return;

        var ground = new WorldItemObject(x, y, drop.Item);
        uint itemId = instance.Ground.Add(ground, player);
        await global::Game.SendGroundItem(player, itemId, ground, "rose petal cluster drops an Originator map", justDropped: true);
        await global::Game.SendWorldRemoval(player, id, "remove collected rose petal cluster");
    }

    static async Task Spawn(Player player, InstanceState instance)
    {
        if (QuestObjectTypes.Find(Path) is not { } type || !QuestObject.CanSerialize(type.Components)) return;
        var packs = player.Area.Monsters.Values.Where(m => m.PackId > 0).Select(m => m.SpawnAnchor)
            .Concat(instance.World.HeldBackMonsters.Where(m => m.PackId > 0).Select(m => (m.X, m.Y)))
            .Distinct().OrderBy(cell => cell.Y).ThenBy(cell => cell.X).ToArray();
        var layout = player.Layout;
        var at = packs.Length == 0
            ? layout.Near((layout.SpawnX + 18, layout.SpawnY + 6))
            : packs[global::Game.AreaRng(player).Next(packs.Length)];
        uint id = player.TakeObjectId();
        var cluster = new QuestObject(at.X, at.Y, type.Components);
        if (await global::Game.SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(Path), cluster.Blob()),
                "create a rose petal cluster", wake: true, awaitBirth: false))
            instance.ContentState[Cluster] = $"{id},{at.X},{at.Y}";
    }
}
