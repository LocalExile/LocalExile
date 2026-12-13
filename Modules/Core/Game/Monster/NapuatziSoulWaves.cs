using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

static class NapuatziSoulWaves
{
    internal const int Parent = 8050;
    const int Pulse = 6956;

    internal static bool IsDispatch(MonsterCatalog.Variety? variety, int effect) => variety?.Row == 7816 && effect == 8606;

    internal static async Task Release(Player player, uint id, SpawnedMonster boss, (int X, int Y) origin, (int X, int Y) aim)
    {
        var rows = ClientTables.TableOrNull("MoveDaemon");
        double heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        for (int key = 41; key <= 42; key++)
            if (rows?.Row(key - 2) is { } row && row.Int("__col0") == key)
                await Launch(player, id, boss, origin, heading, row);
    }

    static async Task Launch(Player player, uint id, SpawnedMonster boss, (int X, int Y) origin, double heading, ClientRow row)
    {
        int rowId = row.Int("MonsterVarietiesKeys");
        if (Monsters.Find(rowId.ToString()) is not { Supported: true } kind) return;
        var instance = player.Instance;
        var area = player.Area;
        bool Present(Player peer) => !peer.Closed && !peer.LeavingArea
            && ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area);
        Player? Viewer() => Present(player) ? player : instance.PlayersExcept(player.Id).FirstOrDefault(Present);

        double facing = heading + row.Int("__col4") * Math.PI / 180;
        double distance = row.Int("__col3");
        double lifetime = distance / Math.Max(1, row.Int("__col2"));
        var finish = (X: origin.X + (int)Math.Round(distance * Math.Cos(facing)),
            Y: origin.Y + (int)Math.Round(distance * Math.Sin(facing)));
        uint daemon = await SpawnMonster(player, kind, boss.Level, MonsterRarity.Normal,
            origin.X, origin.Y, friendly: true, scripted: true, nonBlocking: true, instanceOwned: true,
            extraStats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1)],
            ownedAdmission: () => MonsterPresent(player, id, boss));
        if (daemon == 0 || !area.Monsters.TryGetValue(daemon, out var body)) return;

        double now = AreaTime(player);
        var from = body.Walk.Position(now);
        body.Walk.Slide(finish.X, finish.Y, lifetime, now);
        await SendWorldRecord(player, daemon, InstanceProtocol.ActionStarted(daemon, from.X, from.Y,
            finish.X, finish.Y, AtlasBosses.MoveSkill, player.NextActionSequence(), player.MonsterOrderFlags), null);
        double until = now + lifetime;
        double radius = (ClientTables.TableOrNull("GeometryAttack")?.Row(243)?.Int("__col6") ?? 12)
            * boss.Effects.AreaScaleFactor;
        var hit = BossKits.AttackFor(player, kind, boss.Level, Pulse, 0) with { Effect = Pulse, Spell = true };
        var contacts = new HashSet<uint>();
        SendAfter(player, .05, Step);

        async Task Step()
        {
            if (Viewer() is not { } viewer) return;
            double frame = AreaTime(viewer);
            bool Current() => MonsterPresent(viewer, id, boss) && ReferenceEquals(area.Monsters.GetValueOrDefault(daemon), body);
            if (Current())
            {
                var at = body.Walk.Position(frame);
                foreach (var target in instance.Presence.PlayersExcept(viewer.Id).Prepend(viewer).Where(Present))
                    await ArenaHazards.Hit(target, id, boss, hit, point => ArenaHazards.Distance(point, at) <= radius,
                        Current, 1, true, true, contacts.Add);
                if (frame < until)
                {
                    SendAfter(viewer, .05, Step);
                    return;
                }
            }
            using (ProjectileMutation(viewer, advance: false))
            {
                if (!ReferenceEquals(area.Monsters.GetValueOrDefault(daemon), body)) return;
                area.Monsters.Remove(daemon);
                instance.World.MonsterOrigins.TryRemove(daemon, out _);
            }
            await SendWorldRemoval(viewer, daemon);
        }
    }
}
