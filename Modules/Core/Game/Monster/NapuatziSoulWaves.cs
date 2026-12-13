using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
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

    internal static async Task ReleaseQuad(Player player, uint id, SpawnedMonster boss,
        (int X, int Y) origin, (int X, int Y) aim)
    {
        var geal = ClientTables.TableOrNull("ExecuteGEAL")?.Row(33);
        if (geal?.TextOrNull("Id") != "34") return;
        var rows = ClientTables.TableOrNull("MoveDaemon");
        var allowed = geal?.Texts("MetadataIDs").ToHashSet(StringComparer.Ordinal);
        double heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double start = (geal?.Int("__col2") ?? 750) / 1000d;
        for (int side = 0; side < 4; side++)
        {
            if (rows?.Row(41 + side) is not { } row || row.Int("__col0") != 43 + side
                || Monsters.Find(row.Int("MonsterVarietiesKeys").ToString()) is not { } kind
                || allowed?.Contains(kind.Id) != true) continue;
            int geometry = side == 0 ? 245 : 257 + side;
            double direction = heading + side * Math.PI / 2;
            await Launch(player, id, boss, origin, direction, row, (6957 + side, geometry, start));
        }
    }

    static async Task Launch(Player player, uint id, SpawnedMonster boss, (int X, int Y) origin, double heading, ClientRow row,
        (int Effect, int Geometry, double Delay)? explosion = null)
    {
        int rowId = row.Int("MonsterVarietiesKeys");
        if (Monsters.Find(rowId.ToString()) is not { Supported: true } kind) return;
        var instance = player.Instance;
        var area = player.Area;
        bool Present(Player peer) => !peer.Closed && !peer.LeavingArea
            && ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area);
        Player? Viewer() => Present(player) ? player : instance.PlayersExcept(player.Id).FirstOrDefault(Present);

        double facing = explosion is null ? heading + row.Int("__col4") * Math.PI / 180 : heading;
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
        double ends = explosion is { } quad ? now + Math.Max(lifetime, quad.Delay) : until;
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
                if (frame >= ends && explosion is { } blast)
                    await Detonate(viewer, at, blast.Effect, blast.Geometry, Current);
                if (frame < ends)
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

        async Task Detonate(Player viewer, (int X, int Y) at, int effect, int geometry, Func<bool> current)
        {
            var shape = ClientTables.TableOrNull("GeometryAttack")?.Row(geometry);
            if (shape is not { } rect) return;
            double scale = boss.Effects.AreaScaleFactor;
            double length = rect.Int("__col6") * scale, halfWidth = rect.Int("__col7") * scale / 2;
            double x = Math.Cos(facing), y = Math.Sin(facing);
            var payload = BossKits.AttackFor(viewer, kind, boss.Level, effect, 0) with { Effect = effect, Spell = true };
            bool InRectangle((int X, int Y) point)
            {
                double dx = point.X - at.X, dy = point.Y - at.Y;
                double ahead = x * dx + y * dy;
                return ahead >= 0 && ahead <= length && Math.Abs(x * dy - y * dx) <= halfWidth;
            }
            int artRow = rect.Ints("Animation").FirstOrDefault();
            if (ClientTables.TableOrNull("MiscAnimated")?.Row(artRow)?.TextOrNull("AOFile") is { } art)
            {
                var effects = new List<TimedEffect>();
                await SpawnTimedEffect(viewer, effects, at, art, AreaTime(viewer) + .5, (float)scale, (float)facing);
                SendAfter(viewer, .5, () => Viewer() is { } observer ? ClearAllEffects(observer, effects) : Task.CompletedTask);
            }
            foreach (var target in instance.Presence.PlayersExcept(viewer.Id).Prepend(viewer).Where(Present))
                await ArenaHazards.Hit(target, id, boss, payload, InRectangle, current);
        }
    }
}
