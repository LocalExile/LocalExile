using System.Text.Json;
using GameServer.Core;
using GameServer.Modding;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

internal static class Safehouses
{
    public const ushort OpenId = 0x024f;
    const string Key = "Betrayal.safehouse";
    internal sealed record Raid(Guid Token, Job Job, int Leader, Member[] Members);

    internal static MapDevice.MapArea? Area(Job job)
    {
        if (ClientTables.TableOrEmpty("BetrayalJobs").Row((int)job)?.IntOrNull("WorldAreasKey") is not int row
            || ClientTables.TableOrEmpty("WorldAreas").Row(row) is not { } area
            || area.Text("Id") is not { } id || area.Text("Name") is not { } name || !ServerLevels.Supported.Contains(id)) return null;
        int level = area.Int("AreaLevel");
        return new((ushort)area.Int("HASH16"), id, name, Math.Clamp(level - 67, 1, 16))
        {
            Level = level, UsesAtlas = false, TierStats = false, IsMapArea = false,
        };
    }

    // The native button sends a BetrayalJobs row. Keep the earned intelligence until the leader is actually dealt with.
    public static async Task<bool> Open(Player player, byte[] bytes)
    {
        if (bytes is not [_, _, >= 1 and <= 4] || player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        var job = (Job)bytes[2];
        var user = PlayerOf(player);
        if (!OwnHideout(player) || MapDeviceHere(player) is null || MapDevice.OpenPortalsFromDevice is not { } open)
        {
            await user.Tell("Speak to Jun in your hideout with a Map Device to raid a Safehouse.");
            return true;
        }
        lock (player.Npcs)
            if (!player.Npcs.Values.Any(n => n.Npc.Id == "Metadata/NPC/League/Betrayal/BetrayalNinjaCopHideout")) return true;
        if (Area(job) is not { } area)
        {
            await user.Tell(ServerLevels.UnsupportedMessage);
            return true;
        }
        if (MapDevice.OpenOf(CharacterName(player)) is { Left.Count: > 0 })
        {
            await user.Tell("Your Map Device already has open portals.");
            return true;
        }
        var board = BetrayalBoard.Load(player);
        int leader = board.Leaders.GetValueOrDefault(job);
        if (board.Intelligence.GetValueOrDefault(job) < 100 || !board.Free(leader)) return true;
        var members = board.Available().Where(m => m.Job == job).OrderByDescending(m => m.Row == leader).ToArray();
        if (members.Length == 0 || members[0].Row != leader || members.Any(m => Monsters.Find(m.Variety) is not { Supported: true }))
            return true;
        var raid = new Raid(Guid.NewGuid(), job, leader, members);
        if (!BetrayalBoard.Change(player, b =>
        {
            if (b.Revision != board.Revision) return false;
            b.RaidToken = raid.Token;
            return true;
        })) return true;
        var data = new Dictionary<string, string> { [Key] = JsonSerializer.Serialize(raid) };
        if (await open(player, area, MapMods.None, data, MapDevice.PortalCount) is null)
            await user.Tell("Unable to open Safehouse portals.");
        else
            await user.Tell("Safehouse rewards drop beside the defeated members. Special crafting rooms are unavailable.");
        return true;
    }

    internal static Raid? Current(Player player) =>
        MapRunOf(player)?.ContentData?.GetValueOrDefault(Key) is { } text ? JsonSerializer.Deserialize<Raid>(text) : null;

    // Select a reachable arena. Every defender starts when the party approaches the same spot.
    internal static List<BetrayalEncounter.Live> Place(AreaPopulated area, Raid raid, Random rng)
    {
        var player = area.Player;
        var layout = player.Layout;
        if (layout.Walkable is not { } walkable) return [];
        var reachable = AreaPopulation.Reachable(layout.GridW, layout.GridH, walkable, (layout.SpawnX, layout.SpawnY));
        var spot = (X: layout.SpawnX, Y: layout.SpawnY);
        for (int i = 0; i < 12; i++)
        {
            if (AreaPopulation.EncounterSpot(area, area.Taken, rng) is not { } cell) break;
            if (reachable != null && !reachable[cell.Y * layout.GridW + cell.X]) continue;
            spot = cell;
            break;
        }
        var result = new List<BetrayalEncounter.Live>();
        foreach (var member in raid.Members)
        {
            var cell = layout.Near((spot.X + rng.Next(-12, 13), spot.Y + rng.Next(-12, 13)));
            if (reachable != null && !reachable[cell.Y * layout.GridW + cell.X]) cell = spot;
            var plan = new BetrayalPlan.Plan(member, cell, 0, spot, 0, 0, [], [], [])
                { Raid = raid, ActivationCell = spot };
            result.Add(new(new(plan, area.Level)) { Reinforcement = member.Row != raid.Leader });
        }
        return result;
    }
}
