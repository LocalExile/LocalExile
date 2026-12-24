using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Ancient Sculptor (Bazaar map boss): its skills TriggerSpawnersMapMaleStatue [6024] and TriggerSpawnersMapFemaleStatue
/// [6025] wake one large statue each. Their trigger_spawners_override_row (12 and 13) is the client's TriggerSpawners row,
/// one based: rows 11 and 12 of data/triggerspawners.datc64 name the two spawner objects the arena's tiles place (client.db
/// keeps only the string offsets of that column). Each spawner draws the .ao of the MapBoss statue variety beside it below.
/// Half life is poewiki's "about 50%"; the statues are normal monsters without rewards (ours).
/// </summary>
public static class AncientSculptorStatues
{
    public const string Area = "MapWorldsBazaar";
    public const string Sculptor = "Metadata/Monsters/Undying/CityStalkerMaleMapBossBazaar";

    static readonly (int Effect, int Row, string State, string Spawner, string Statue)[] Statues =
    [
        (6024, 12, "ancient-sculptor-statue-6024", "Metadata/Monsters/Statue/MaleLarge/Spawner_StoneStatueLargeMaleMapBoss",
            "Metadata/Monsters/Statue/StoneStatueLargeBossMaleMapBoss"),
        (6025, 13, "ancient-sculptor-statue-6025", "Metadata/Monsters/Statue/FemaleLarge/Spawner_GoldStatueLargeFemaleMapBoss",
            "Metadata/Monsters/Statue/GoldStatueLargeBossFemaleMapBoss"),
    ];

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused
            || !IsMonsterRunner(player) || player.Layout.Level is not { } level)
            return;
        var instance = player.Instance;
        if (instance.HasState(Statues[0].State) && instance.HasState(Statues[1].State)) return;
        // With two map bosses, either one at half life wakes them.
        SpawnedMonster? boss = null;
        foreach (var m in player.Area.Monsters.Values)
            if (m.Variety?.Id == Sculptor && !m.Dead && m.Life > 0 && (ulong)m.Life * 2 <= m.MaxLife)
            {
                boss = m;
                break;
            }
        if (boss is null) return;
        foreach (var (effect, row, woken, spawner, statue) in Statues)
        {
            // The runner may leave while the statue before is being spawned.
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
            if (instance.HasState(woken)) continue;
            var stats = NativeMonsterSkillStats(SkillsFor(player), effect, 1);
            var at = level.TileMonsterObjects.FirstOrDefault(o => o.Type == spawner);
            if (NativeMonsterStat(stats, Stat.TriggerSpawnersOverrideRow) != row || at is null
                || Monsters.Find(statue) is not { Supported: true } variety)
                continue;
            instance.SetState(woken);
            var spot = WalkableNear(player, (at.X, at.Y));
            uint id = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, spot.X, spot.Y,
                rotation: at.Rotation, owned: (_, m) => { m.NoRewards = true; m.Aggro = true; });
            // Not created: the next runner tries again.
            if (id == 0) instance.ClearState(woken);
        }
    }
}
