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

    static readonly Dictionary<string, int> WingRooms = Enumerable.Range(1, 4).ToDictionary(
        wing => $"Metadata/Terrain/Dungeon/Rooms/Unique/map_legends_miniboss_{wing}.arm",
        wing => wing, StringComparer.OrdinalIgnoreCase);

    internal static void ConfigureRoutes(Player player)
    {
        if (player.Layout.Id != Area || player.Layout.Level is not { } level) return;
        foreach (var room in level.Records.SelectMany(record => record.Rooms))
        {
            if (!WingRooms.TryGetValue(room.Room.Path, out int wing)) continue;
            void Skip(string reason) =>
                Console.WriteLine($"[gateway] [Olmec's Sanctum] wing {wing}: door routes unchanged ({reason})");
            if (!room.Room.PointsLoaded || room.Orientation is < 0 or > 7 || room.Width <= 0 || room.Height <= 0)
            {
                Skip("incomplete room or invalid orientation");
                continue;
            }
            long x0 = (long)room.X * 23, y0 = (long)room.Y * 23;
            long x1 = ((long)room.X + room.Width) * 23, y1 = ((long)room.Y + room.Height) * 23;
            bool Inside(int x, int y) => x >= x0 && x < x1 && y >= y0 && y < y1;
            if (x0 < 0 || y0 < 0 || x1 > player.Layout.GridW || y1 > player.Layout.GridH)
            {
                Skip("room outside the layout");
                continue;
            }
            // These rooms author the exterior telepad first, then the arena telepad. The layout's generic
            // same-room pairing puts the return gate outside and the arena gate inside, targeting the exterior.
            var points = room.Room.Points.Where(point => point.Name == "telepad").ToArray();
            if (points.Length != 2 || points.Any(point => !float.IsFinite(point.X) || !float.IsFinite(point.Y)
                || point.X < 0 || point.Y < 0 || point.X >= room.Room.Width * 23 || point.Y >= room.Room.Height * 23))
            {
                Skip("missing or invalid telepads");
                continue;
            }
            var pads = points.Select(point =>
            {
                var (x, y) = Orientation.Map(room.Orientation, (int)point.X, (int)point.Y,
                    room.Room.Width * 23, room.Room.Height * 23);
                return (X: room.X * 23 + x, Y: room.Y * 23 + y);
            }).ToArray();
            if (pads[0] == pads[1] || pads.Any(pad => !Inside(pad.X, pad.Y)))
            {
                Skip("coincident or misplaced telepads");
                continue;
            }
            var gates = player.Layout.AreaTransitions.Where(g => g.Transition.TeleportTo.HasValue
                && g.Transition.Feature is null && g.Transition.DestinationHash16 == player.Layout.Hash
                && Inside(g.Transition.GridX, g.Transition.GridY)
                && (g.Transition.TeleportNumber == wing || g.Transition.TeleportNumber == wing + 4)).ToArray();
            if (gates.Length != 2 || gates[0].Transition.TeleportNumber == gates[1].Transition.TeleportNumber)
            {
                Skip("incomplete or ambiguous door pair");
                continue;
            }
            static long Distance((int X, int Y) pad, AreaTransitionObject gate)
            {
                long dx = (long)pad.X - gate.GridX, dy = (long)pad.Y - gate.GridY;
                return dx * dx + dy * dy;
            }
            var outside = gates.MinBy(g => Distance(pads[0], g.Transition));
            var inside = gates.MinBy(g => Distance(pads[1], g.Transition));
            if (outside.Id == inside.Id || pads.Any(pad =>
                Distance(pad, gates[0].Transition) == Distance(pad, gates[1].Transition)))
            {
                Skip("ambiguous door placement");
                continue;
            }
            var back = gates.Single(g => g.Transition.TeleportNumber == wing).Transition;
            var entry = gates.Single(g => g.Transition.TeleportNumber == wing + 4).Transition;
            if (back.TeleportTo is not { } target || Inside(target.X, target.Y)
                || target.X < 0 || target.Y < 0 || target.X >= player.Layout.GridW || target.Y >= player.Layout.GridH
                || (entry.TeleportTo != pads[0] && entry.TeleportTo != pads[1]))
            {
                Skip("invalid return or arena target");
                continue;
            }
            player.ReplaceAreaTransition(outside.Id, outside.Transition with
            {
                TeleportTo = pads[1], TeleportNumber = wing + 4, LayoutDisabled = false, Label = entry.Label,
            });
            player.ReplaceAreaTransition(inside.Id, inside.Transition with
            {
                TeleportTo = back.TeleportTo, TeleportNumber = wing, LayoutDisabled = true, Label = back.Label,
            });
        }
    }

    internal static bool IsWingEntrance(AreaLayout layout, AreaTransitionObject transition) =>
        layout.Id == Area && !transition.LayoutDisabled && transition.TeleportTo is not null
        && transition.TeleportNumber is >= 5 and <= 8;

    internal static bool IsWingReturn(AreaLayout layout, AreaTransitionObject transition) =>
        layout.Id == Area && transition.LayoutDisabled && transition.TeleportTo is not null
        && transition.TeleportNumber is >= 1 and <= 4;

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
