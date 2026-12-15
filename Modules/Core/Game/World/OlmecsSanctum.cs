using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

internal static class OlmecsSanctum
{
    internal const string Area = "MapWorldsBoneCryptUnique";
    const string Root = "Metadata/Monsters/Totems/olmec_totem/";
    const string WingBossPrefix = Root + "MapTotemBossLegends";
    internal const string CentralBoss = WingBossPrefix + "Main";
    static readonly string CentralSpawned = Quests.InstanceFlag("olmec:central-spawned");
    static readonly string CentralStarted = Quests.InstanceFlag("olmec:central-started");
    static readonly RuleTable<InstanceState, Encounter> Encounters = new();

    internal sealed record CentralTotem(int Number, string Variety, PlacedTileObject Point);
    sealed class Encounter
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public PlacedTileObject? Center;
        public CentralTotem[]? Totems;
        public bool Complete;
    }

    internal static PlacedTileObject? BossPoint(IReadOnlyList<PlacedTileObject>? objects) =>
        objects?.FirstOrDefault(o => o.Type == "Metadata/Terrain/EndGame/MapIncaUniqueLegends/Objects/LegendsBossSpawner");

    static string Summoned(int number) => Quests.InstanceFlag("olmec:central-totem:" + number);

    internal static CentralTotem[] Plan(IReadOnlyList<PlacedTileObject> objects)
    {
        List<CentralTotem> totems = [];
        for (int i = 1; i <= 4; i++)
        {
            var point = objects.FirstOrDefault(p => p.Type.Equals(Root + "OlmecTotemSpawner" + i,
                StringComparison.OrdinalIgnoreCase));
            if (point is not null) totems.Add(new(i, WingBossPrefix + i + "summoned", point));
        }
        return [.. totems];
    }

    public static async Task Tick(Player player)
    {
        if (!Game.CurrentGameWork || !player.Connection.PlayerSent || player.PlayerLife == 0 || player.Paused
            || Game.InGracePeriod(player)) return;
        await SummonCentralTotems(player);
    }

    internal static async Task SummonCentralTotems(Player player)
    {
        if (player.Layout.Id != Area || player.Layout.Level?.RoomObjects is not { } objects) return;
        var instance = player.Instance;
        var encounter = Encounters.GetOrCreateValue(instance);
        if (encounter.Complete || !encounter.Gate.Wait(0)) return;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        try
        {
            if (!Current()) return;
            // The central chamber is accessible at entry. Only release its boss after all four wings.
            if (!instance.HasState(CentralSpawned) && (encounter.Center ??= BossPoint(objects)) is { } center)
            {
                foreach (string wing in Wings)
                    if (!instance.HasState(wing)) return;
                if (Game.Monsters.Find(CentralBoss) is not { Supported: true } variety) return;
                byte level = (byte)(Game.MapRunOf(player)?.Area.Level ?? 68);
                await Game.SpawnMonster(player, variety, level, MonsterRarity.Unique, center.X, center.Y,
                    rotation: center.Rotation, ownedCurrent: Current, owned: (_, _) => instance.SetState(CentralSpawned));
                if (!Current()) return;
            }
            byte bossLevel;
            bool engaged;
            using (Game.ProjectileMutation(player))
            {
                var boss = player.Area.Monsters.Values.FirstOrDefault(m =>
                    m.Hostile && !m.Dead && m.Life > 0 && m.Variety?.Id == CentralBoss);
                if (boss is null) return;
                bossLevel = boss.Level;
                engaged = boss.Aggro || boss.Life < boss.MaxLife;
            }
            if (!instance.HasState(CentralStarted))
            {
                if (!engaged) return;
                instance.SetState(CentralStarted);
            }
            var totems = encounter.Totems ??= Plan(objects);
            foreach (var totem in totems)
            {
                if (!Current()) return;
                string summoned = Summoned(totem.Number);
                if (instance.HasState(summoned) || Game.Monsters.Find(totem.Variety) is not { Supported: true } variety)
                    continue;
                var point = totem.Point;
                await Game.SpawnMonster(player, variety, bossLevel, MonsterRarity.Unique, point.X, point.Y,
                    log: false, rotation: point.Rotation, placement: Game.MonsterPlacement.Established,
                    ownedCurrent: Current, owned: (_, monster) =>
                    {
                        monster.NoRewards = true;
                        monster.ExcludedFromRemaining = true;
                        instance.SetState(summoned);
                    });
            }
            encounter.Complete = totems.All(totem => instance.HasState(Summoned(totem.Number)));
        }
        finally { encounter.Gate.Release(); }
    }

    static readonly string[] Wings = Enumerable.Range(1, 4)
        .Select(wing => Quests.InstanceFlag("olmec:wing-defeated:" + wing)).ToArray();
    static string Defeated(int wing) => Wings[wing - 1];

    internal static bool? GateShown(Player player, AreaTransitionObject transition)
    {
        if (player.Layout.Id != Area || !transition.LayoutDisabled || transition.TeleportTo is null
            || transition.TeleportNumber is not int wing || wing is < 1 or > 4) return null;
        return player.Instance.HasState(Defeated(wing));
    }

    static bool IsWingBoss(string variety, out int wing)
    {
        wing = variety.Length == WingBossPrefix.Length + 1
            && variety.StartsWith(WingBossPrefix, StringComparison.Ordinal) && variety[^1] is >= '1' and <= '4'
            ? variety[^1] - '0' : 0;
        return wing != 0;
    }

    internal static async Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Layout.Id != Area || !IsWingBoss(kill.Monster.VarietyId, out int wing)
            || !player.Instance.SetState(Defeated(wing))) return;
        await UpdateWingGates(player);
    }

    // Minion, totem, trap and mine kills reach GameEvents.Kill without MonsterKilled.
    internal static void OnIndirectKilled(KillContext kill)
    {
        var player = kill.Player;
        if (kill.PlayerKill || player.Layout.Id != Area || !IsWingBoss(kill.VarietyId, out int wing)
            || !player.Instance.SetState(Defeated(wing))) return;
        kill.Later(() => UpdateWingGates(player));
    }

    static async Task UpdateWingGates(Player player)
    {
        foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
            await Game.UpdateShownTransitions(peer, "Olmec's Sanctum wing defeated");
    }
}
