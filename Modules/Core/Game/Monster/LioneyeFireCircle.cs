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
                var visual = StagedAttack.Visual(player, circleId);
                var instance = player.Instance;
                async Task Animate()
                {
                    using var cleanup = visual;
                    bool Present(Player peer) => MonsterPresent(peer, id, boss) && !StagedAttack.HeldGeneral(boss);
                    Task State(Player peer, byte state) => SendWorldRecord(peer, circleId,
                        InstanceEntities.TransitionableUpdate(circleId, component, state), null, still: () => Present(peer));
                    if (LiveAreaPlayer(player, instance) is not { } first || !Present(first)) return;
                    await State(first, 2);
                    await AreaDelay(first, .5);
                    if (LiveAreaPlayer(player, instance) is not { } peer || !Present(peer)) return;
                    await State(peer, 3);
                    await AreaDelay(peer, Math.Max(0, (spawn?.Int("__col3") ?? 4) - .5));
                    if (LiveAreaPlayer(player, instance) is not { } remaining || !Present(remaining)) return;
                    await State(remaining, 4);
                    await AreaDelay(remaining, .5);
                }
                StagedAttack.After(player, 0, Animate);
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
        foreach (var peer in current.PlayersSnapshot)
            if (StagedAttack.Eligible(peer, current))
                await ArenaHazards.Hit(peer, id, boss, fire, InRing, Casting);
    }

    internal static async Task PlaceBombardment(Player player, uint id, SpawnedMonster boss, int action, MonsterAttack attack, (int X, int Y) center)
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
            if (!MonsterActionCurrent(player, id, boss, action)) return;
            double angle = point * 2 * Math.PI / count;
            var position = (X: center.X + (int)Math.Round(radial * Math.Cos(angle)),
                Y: center.Y + (int)Math.Round(radial * Math.Sin(angle)));
            if (player.Layout.WalkableFor(position.X, position.Y, 0) && !player.Barrier.Contains(position))
                await PlaceMonsterMarker(player, id, boss, hit, strike, position, action);
        }
    }
}
