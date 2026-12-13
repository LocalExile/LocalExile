using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string EntranceJun = "Metadata/Monsters/LeagueBetrayal/MasterNinjaCopSafehouse";
    const string Escort = "Metadata/Monsters/LeagueBetrayal/BetrayalOriathBlackguardEscort1";
    const string AmbushMarker = "Metadata/Monsters/LeagueBetrayal/AssassinationSpawners/AssassinationEncounter_SafehouseTrigger";
    const string FortSpawner = "Metadata/Monsters/LeagueBetrayal/FortSpawners/FortEncounterTier1_";

    // Neither the two Catarina rooms nor a safehouse's reward wing has pack points.
    // They share terrain records with ordinary packs, so the generic boss-subgraph
    // rule cannot separate them. Leave the approaches and the safehouse fight intact.
    static async Task ReserveRooms(Player player)
    {
        const string mastermind = "Metadata/Terrain/Leagues/Betrayal/MastermindFight/Rooms/Unique/";
        const string rewards = "Metadata/Terrain/Leagues/Betrayal/SafeHouses/Arena/Rooms/";
        if (player.Layout.Level is not { } level) return;
        var arenas = level.Rooms.Where(r => r.Path is mastermind + "entrance.arm" or mastermind + "boss_arena.arm"
            || r.Path.StartsWith(rewards + "room_", StringComparison.OrdinalIgnoreCase)
            || r.Path.StartsWith(rewards + "loothallway", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (arenas.Length == 0) return;
        bool Inside(int x, int y)
        {
            foreach (var r in arenas)
                if (x >= r.X && y >= r.Y && x < r.X + r.Width && y < r.Y + r.Height) return true;
            return false;
        }

        var world = player.Instance.World;
        var active = player.Area;
        List<uint> removed = [];
        int held;
        using (ProjectileMutation(player, advance: false))
        {
            held = world.HeldBackMonsters.RemoveAll(m => m.Planned && m.PackId > 0 && m.Hostile
                && m.Rarity != MonsterRarity.Unique && Inside(m.X, m.Y));
            double now = AreaTime(player);
            foreach (var (id, m) in active.Monsters)
            {
                if (m.PackId <= 0 || m.Dead || !m.Hostile || m.Rarity == MonsterRarity.Unique || m.Variety?.BossHealthBar == true) continue;
                var at = m.Walk.Position(now);
                if (Inside(at.X, at.Y)) removed.Add(id);
            }
            foreach (uint id in removed)
            {
                if (!active.Monsters.Remove(id, out var m)) continue;
                m.Dead = true;
                m.Life = 0;
                m.ActionGeneration++;
                world.MonsterOrigins.TryRemove(id, out _);
            }
            if (removed.Count != 0) active.MonstersVersion++;
        }
        if (held + removed.Count == 0) return;
        foreach (uint id in removed) await SendWorldRemoval(player, id, "Betrayal reserved room");
        await SendRemainingMonsters(player, force: true);
        Console.WriteLine($"[betrayal] kept {held} deferred and {removed.Count} active pack monsters out of reserved rooms");
    }

    // The ordinary safehouse packs are already scattered by area. These are the separate
    // named placements in the entrance, canyon and slums room point lists.
    static async Task PlaceApproach(Player player, BetrayalRun leader)
    {
        if (player.Layout.Level is not { } level) return;
        bool mastermind = leader.Plan.MastermindStage == 1;
        string entrance = mastermind ? Investigation.CatarinaJun : EntranceJun;
        foreach (var point in level.RoomObjects)
        {
            if (point.Type == entrance && leader.Jun == 0 && Monsters.Find(point.Type) is { Supported: true } jun)
            {
                // The entrance actor has no conversation. Jun's options belong to
                // the defeated encounter, including the Mastermind's epilogue.
                leader.Jun = await SpawnMonster(player, jun, leader.Level, MonsterRarity.Normal, point.X, point.Y,
                    friendly: true, instanceOwned: true, scripted: true, nonBlocking: true,
                    rotation: point.Rotation, bulk: true, placement: MonsterPlacement.Established,
                    owned: (_, body) => { body.DamageImmune = true; body.NoRewards = true; });
            }
            else if (!mastermind && point.Type is (Escort or Scientist + "1" or Scientist + "2")
                     && Monsters.Find(point.Type) is { Supported: true } guard)
                await SpawnMonster(player, guard, leader.Level, MonsterRarity.Normal, point.X, point.Y,
                    rotation: point.Rotation, bulk: true, placement: MonsterPlacement.Established);
        }
    }

    static async Task LeaveEntrance(Player player, uint id)
    {
        using (ProjectileMutation(player))
        {
            if (player.Area.Monsters.Remove(id, out var body))
            {
                player.Area.MonstersVersion++;
                body.Dead = true;
                body.ActionGeneration++;
            }
            player.Instance.World.MonsterOrigins.TryRemove(id, out _);
        }
        await SendWorldRemoval(player, id, "Betrayal Jun leaves the entrance");
    }

    internal sealed record AmbushPoint(int X, int Y, int SiegePack);

    // The shore trigger and the numbered fortress spawners each fire once. Use
    // the ordinary area packs only if this client's placement has no spawn row.
    async Task GuardApproach(Player player, Live leader, double now)
    {
        if (player.Layout.Level is not { } level || now < leader.NextAmbushCheck) return;
        leader.NextAmbushCheck = now + .25;
        var points = leader.Ambushes ??= [.. level.RoomObjects
            .Where(o => o.Type is AmbushMarker or FortSpawner + "1" or FortSpawner + "2" or FortSpawner + "3")
            .Select(o => new AmbushPoint(o.X, o.Y, o.Type == AmbushMarker ? 0 : o.Type[^1] - '0'))];
        if (points.Count == 0) return;
        var clients = Clients(player);
        for (int i = points.Count - 1; i >= 0; i--)
        {
            var (x, y, siege) = points[i];
            if (!clients.Any(c => c.PlayerLife > 0 && Distance((x, y), c.Walk.Position(now)) <= StartDistance)) continue;
            points.RemoveAt(i);
            if (!player.Instance.SetState($"Betrayal.ambush.{x}.{y}")) continue;
            var rng = AreaRng(player);
            List<Wave> added = [];
            if (siege > 0) AddPoint(added, FortSpawner + siege, leader.Run.Level, (x, y), now, rng);
            else
            {
                AddPoint(added, AssassinSpawner, leader.Run.Level, (x, y), now, rng);
                AddPoint(added, AssassinSpawner + "Champ", leader.Run.Level, (x, y), now, rng);
            }
            if (added.Count > 0)
            {
                leader.Waves = [.. leader.Waves, .. added];
                Persist(player, leader);
                continue;
            }
            string id = siege > 0 ? "betrayal-siegepack" + siege : "betrayal-safehouse-assassin" + rng.Next(1, 6);
            if (Packs.Find(id) is not { } pack) continue;
            bool Floor(int cx, int cy) => (uint)cx < player.Layout.GridW && (uint)cy < player.Layout.GridH
                && player.Layout.WalkableFor(cx, cy, 1);
            var spawns = AreaPopulation.AtPacks([(pack, x, y, MonsterRarity.Normal)], Floor,
                row => Monsters.Find(row) is { Supported: true }, rng.Next());
            foreach (var guard in spawns)
                if (Monsters.Find(guard.Variety) is { Supported: true } variety)
                    await SpawnMonster(player, variety, leader.Run.Level, guard.Rarity, guard.X, guard.Y, bulk: true);
            Console.WriteLine($"[betrayal] {id} at ({x}, {y}): {spawns.Count} guards");
        }
    }
}
