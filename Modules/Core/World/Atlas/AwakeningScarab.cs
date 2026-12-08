using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Atlas;

internal static class AwakeningScarab
{
    public static async Task OnAreaPopulated(AreaPopulated area)
    {
        var player = area.Player;
        if (player.Instance is not { } instance
            || global::Game.MapRunOf(player) is not { Atlas: true, Area: { UsesAtlas: true, Tier: >= 16 } } run
            || run.Mods.MapRarity == ItemRarity.Unique
            || global::Game.MapModsOf(player)?.Get(Stat.MapRandomMavenInvitationFromScarab) is not > 0
            || player.Layout.Walkable is not { } walkable)
            return;

        // The Atlas invitations use the player's witness history. The fixed invitations carry their own roster.
        var invitations = new List<MonsterCatalog.Variety[]>();
        foreach (var invitation in MapBossFights.Current.Invitations)
        {
            if (!invitation.IsVoid || invitation.Count == 0 || invitation.Count != invitation.Bosses.Count)
                continue;
            var bosses = new List<MonsterCatalog.Variety>();
            foreach (string id in invitation.Bosses)
            {
                if (global::Game.Monsters.Find(id) is not { Supported: true } boss || boss.Id != id)
                    break;
                bosses.Add(boss);
            }
            if (bosses.Count == invitation.Count) invitations.Add([.. bosses]);
        }
        if (invitations.Count == 0) return;

        var random = new Random(area.Seed ^ 0x41574B4E);
        var roster = invitations[random.Next(invitations.Count)];
        if (AreaPopulation.EncounterSpot(area, area.Taken, random) is not { } center) return;

        // Keep an invitation's bosses together in the map, with a usable cell for every member.
        var blocked = area.Taken.ToHashSet();
        var positions = new List<(int X, int Y)>();
        for (int radius = 0; radius <= 24 && positions.Count < roster.Length; radius++)
        {
            for (int y = -radius; y <= radius && positions.Count < roster.Length; y++)
            for (int x = -radius; x <= radius && positions.Count < roster.Length; x++)
            {
                if (Math.Max(Math.Abs(x), Math.Abs(y)) != radius) continue;
                var at = (X: center.X + x, Y: center.Y + y);
                if (blocked.Contains(at) || !walkable(at.X, at.Y)
                    || positions.Any(p => Math.Max(Math.Abs(p.X - at.X), Math.Abs(p.Y - at.Y)) < 4))
                    continue;
                positions.Add(at);
            }
        }
        if (positions.Count != roster.Length || !instance.SetState("awakeningScarab.populated")) return;

        for (int i = 0; i < roster.Length; i++)
        {
            var at = positions[i];
            await global::Game.SpawnMonster(player, roster[i], area.Level, MonsterRarity.Unique, at.X, at.Y,
                log: true, alone: false, unrisen: false, bulk: true,
                owned: (id, _) => AtlasKeystoneMechanics.MarkAwakeningScarabBoss(instance, id));
        }
    }
}
