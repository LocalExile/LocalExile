using GameServer.Core.Protocol.Instance;
using GameServer.Core;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string Wall = "Metadata/Monsters/LeagueBetrayal/FortWall/FortWall";
    const string Cannon = "Metadata/Monsters/LeagueBetrayal/FortTurret/FortTurret1";

    // Fort rooms name actual varieties in their point list, separate from the guard
    // markers in the object list. These are fixed placements, including turrets off the
    // walk grid. Keep living collision on the walls and the normal damage/kill path.
    static async Task PlaceFort(Player player, byte level, bool raid)
    {
        if (player.Layout.Level is not { } layout) return;
        string wall = raid ? Wall + "Safehouse" : Wall;
        string cannon = raid ? Cannon + "Safehouse" : Cannon;
        int walls = 0, turrets = 0;
        // Only FortWall.ot sets additional_life_scaling_index = 3.
        int life = raid ? 0 : ClientTables.TableOrEmpty("BetrayalWallLifeScalingPerLevel")
            .Where(row => row.Int("Level") == level).Select(row => row.Int("MoreLife")).FirstOrDefault();
        var wallMods = new MonsterModSet([], [], MonsterModEffects.None.Plus(MonsterModCatalog.EncounterLifeStat, life));
        foreach (var point in layout.RoomObjects)
        {
            bool barrier = point.Type == wall;
            if (!barrier && point.Type != cannon || Monsters.Find(point.Type) is not { Supported: true } variety) continue;
            uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, point.X, point.Y,
                rotation: point.Rotation, bulk: true, placement: MonsterPlacement.Established,
                ownedKit: barrier ? null : BossKits.KitFromEffects(player, variety, level,
                    ClientTables.Table("MonsterVarieties").Row(variety.Row)?.Ints("GrantedEffectsKeys") ?? []),
                extraMods: barrier ? wallMods : null, scripted: barrier, owned: (_, body) =>
                {
                    // FortWall inherits Melee. It never swings or chases.
                    if (barrier) body.Attack = null;
                    body.ExcludedFromRemaining = true;
                });
            if (id == 0) continue;
            if (barrier) walls++;
            else turrets++;
        }
        if (walls + turrets != 0) Console.WriteLine($"[betrayal] Fortification: {walls} walls, {turrets} turrets");
    }

    static async Task ClearFort(Player player)
    {
        List<uint> removed = [];
        using (ProjectileMutation(player))
        {
            foreach (var (id, body) in player.Area.Monsters)
            {
                if (body.Dead || !body.ExcludedFromRemaining || body.Variety?.Id is not (Wall or Wall + "Safehouse" or Cannon or Cannon + "Safehouse")) continue;
                body.Dead = true;
                body.Life = 0;
                body.ActionGeneration++;
                removed.Add(id);
            }
            foreach (uint id in removed)
            {
                player.Area.Monsters.Remove(id);
                player.Instance.World.MonsterOrigins.TryRemove(id, out _);
            }
            if (removed.Count > 0) player.Area.MonstersVersion++;
        }
        foreach (uint id in removed)
            await SendWorldRemoval(player, id, "Betrayal fort cleared");
    }
}
