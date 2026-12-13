using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

static class LioneyeFireCircle
{
    internal const int Parent = 8044, Fire = 10755, Bombard = 10753;
    const string Circle = "Metadata/Monsters/LegionLeague/EternalEmpire/LegionEternalEmpireGeneralFireCircle";
    const string Art = "Metadata/Effects/Spells/monsters_effects/League_Legion/EternalEmpire/CircleFlame_DeathlyArrows/";

    internal static async Task Start(Player player, uint id, SpawnedMonster boss, int action, MonsterAttack fire, (int X, int Y) center)
    {
        bool Casting() => MonsterActionCurrent(player, id, boss, action);
        var spawn = ClientTables.TableOrNull("SpawnObject")?.Row(26);
        if (spawn?.Int("Id") == 28 && spawn?.Ints("MiscObjects").Contains(306) == true
            && QuestObjectTypes.Find(Circle) is { } type && QuestObject.CanSerialize(type.Components, haveStateMachine: true)
            && QuestObject.TransitionableIndex(type.Components) is >= 0 and <= byte.MaxValue)
        {
            byte component = (byte)QuestObject.TransitionableIndex(type.Components);
            uint circleId = player.TakeObjectId();
            var body = new QuestObject(center.X, center.Y, type.Components) { StateMachine = new StateMachineData([], 0) };
            if (await SendWorldCreate(player, circleId, () => InstanceEntities.CreateObject(circleId,
                InstanceEntities.ObjectTypeHash(Circle), body.Blob()), null, still: Casting, wake: true, awaitBirth: false))
            {
                var area = player.Area;
                var instance = player.Instance;
                bool Present(Player peer) => !peer.Closed && !peer.LeavingArea
                    && ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area);
                Player? Viewer() => Present(player) ? player : instance.PlayersExcept(player.Id).FirstOrDefault(Present);
                Task State(Player peer, byte state) => SendWorldRecord(peer, circleId,
                    InstanceEntities.TransitionableUpdate(circleId, component, state), null);
                await State(player, 2);
                SendAfter(player, .5, async () =>
                {
                    if (Viewer() is { } peer && MonsterPresent(peer, id, boss)) await State(peer, 3);
                });
                SendAfter(player, Math.Max(.5, spawn?.Int("__col3") ?? 4), async () =>
                {
                    if (Viewer() is not { } peer) return;
                    await State(peer, 4);
                    SendAfter(peer, .5, async () =>
                    {
                        if (Viewer() is { } remaining) await SendWorldRemoval(remaining, circleId);
                    });
                });
            }
        }

        double scale = boss.Effects.AreaScaleFactor;
        var geometry = ClientTables.TableOrNull("GeometryAttack")?.Row(271);
        double inner = (geometry?.Int("__col7") ?? 27) * scale;
        double outer = (geometry?.Int("__col6") ?? 39) * scale;
        bool InRing((int X, int Y) at)
        {
            double range = ArenaHazards.Distance(at, center);
            return range >= inner && range <= outer;
        }
        var current = player.Instance;
        foreach (var peer in current.Presence.PlayersExcept(player.Id).Prepend(player))
            if (ReferenceEquals(peer.Instance, current))
                await ArenaHazards.Hit(peer, id, boss, fire, InRing, Casting);
    }

    internal static async Task PlaceBombardment(Player player, uint id, SpawnedMonster boss, MonsterAttack attack, (int X, int Y) center)
    {
        var trigger = ClientTables.TableOrNull("GeometryTrigger")?.Row(32);
        if (trigger?.Int("Id") != 34) return;
        double scale = boss.Effects.AreaScaleFactor;
        double radial = (trigger?.Int("__col7") ?? 25) * scale;
        int count = Math.Clamp(trigger?.Int("__col11") ?? 7, 1, 32);
        double delay = (trigger?.Int("__col26") ?? 1000) / 1000d;
        double blast = ClientTables.TableOrNull("GeometryAttack")?.Row(270)?.Int("__col6") ?? 8;
        var strike = new MonsterDelayedStrike(delay, Art + "ArrowDown/ArrowDown.ao",
            Art + "ArrowDown_impact/ArrowDown_impact.ao", .5, false);
        var hit = attack with { AreaRadius = blast * scale, AreaHitsAllPlayers = true };
        for (int point = 0; point < count; point++)
        {
            double angle = point * 2 * Math.PI / count;
            var position = (X: center.X + (int)Math.Round(radial * Math.Cos(angle)),
                Y: center.Y + (int)Math.Round(radial * Math.Sin(angle)));
            if (player.Layout.WalkableFor(position.X, position.Y, 0))
                await PlaceMonsterMarker(player, id, boss, hit, strike, position);
        }
    }
}
