using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

static class SanctusHolyBlast
{
    internal const int Parent = 8049;
    const int MainBeam = 6985, MassBeam = 8993, MassBolt = 8994;
    const string Art = "Metadata/Effects/Spells/monsters_effects/League_Legion/Templar/Boss_HolyBlast/";

    internal static bool Handles(int effect) => effect is MainBeam or MassBolt;

    internal static async Task Fire(Player player, uint id, SpawnedMonster boss, int action, int effect,
        (int X, int Y) origin, (int X, int Y) aim)
    {
        if (boss.Variety is not { } variety) return;
        var direction = GroundSlamWave.Direction(origin, aim);
        var instance = player.Instance;
        var area = player.Area;
        bool Present(Player p) => !p.Closed && !p.LeavingArea
            && ReferenceEquals(p.Instance, instance) && ReferenceEquals(p.Area, area);
        bool Current() => MonsterActionCurrent(player, id, boss, action);
        MonsterAttack Attack(int child) => BossKits.AttackFor(player, variety, boss.Level, child, 0) with
        {
            Effect = child, Spell = true, AreaHitsAllPlayers = true
        };

        if (effect == MainBeam)
        {
            var beam = ClientTables.TableOrNull("TriggerBeam")?.Row(15);
            double length = beam?.Int("__col8") ?? 120;
            double width = (beam?.Int("__col12") ?? 10) * boss.Effects.AreaScaleFactor;
            var end = (X: origin.X + (int)Math.Round(direction.X * length),
                Y: origin.Y + (int)Math.Round(direction.Y * length));
            int art = beam?.Ints("__col2").FirstOrDefault() ?? 0;
            if (art is > 0 and <= ushort.MaxValue)
            {
                uint beamId = player.TakeObjectId();
                var body = new BeamEffectObject(origin.X, origin.Y, 0, end.X * BeamEffectObject.WorldPerCell,
                    end.Y * BeamEffectObject.WorldPerCell, 0, (ushort)art);
                if (await SendWorldCreate(player, beamId, () => InstanceEntities.CreateObject(beamId,
                    InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), body.Blob()), null,
                    still: Current, wake: true, awaitBirth: false))
                {
                    SendAfter(player, 1.2058, async () =>
                    {
                        var observer = Present(player) ? player : instance.PlayersExcept(player.Id).FirstOrDefault(Present);
                        if (observer is not null) await SendWorldRemoval(observer, beamId);
                    });
                }
            }

            bool InBeam((int X, int Y) at)
            {
                double dx = at.X - origin.X, dy = at.Y - origin.Y;
                double ahead = dx * direction.X + dy * direction.Y;
                return ahead >= 0 && ahead <= length && Math.Abs(dx * direction.Y - dy * direction.X) <= width / 2;
            }
            var payload = Attack(MainBeam);
            foreach (var peer in instance.Presence.PlayersExcept(player.Id).Prepend(player).Where(Present))
                await ArenaHazards.Hit(peer, id, boss, payload, InBeam, Current);
            return;
        }

        var triggers = ClientTables.TableOrNull("GeometryTrigger");
        foreach (int row in new[] { 19, 20 })
        {
            if (triggers?.Row(row) is not { } trigger) continue;
            int child = trigger.Int("GrantedEffect");
            if (child is not (MassBeam or MassBolt)) continue;
            int count = Math.Clamp(trigger.Int("__col5"), 1, 8);
            double max = trigger.Int("__col7");
            double min = Math.Min(max, trigger.Int("__col8"));
            double span = trigger.Int("__col4") / 1000d;
            double radius = (child == MassBeam ? 8 : 12) * boss.Effects.AreaScaleFactor;
            var hit = Attack(child) with { AreaRadius = radius };
            double angle = Math.Atan2(direction.Y, direction.X);
            for (int i = 0; i < count; i++)
            {
                double bearing = angle + 2 * Math.PI * (i + (child == MassBeam ? 0 : .5)) / count;
                double distance = min + (max - min) * (i + .5) / count;
                var position = (X: origin.X + (int)Math.Round(distance * Math.Cos(bearing)),
                    Y: origin.Y + (int)Math.Round(distance * Math.Sin(bearing)));
                if (!player.Layout.WalkableFor(position.X, position.Y, 0) || player.Barrier.Contains(position))
                    continue;
                var strike = new MonsterDelayedStrike(span * (i + 1) / count,
                    child == MassBolt ? Art + "statue_summon_location.ao" : null,
                    Art + (child == MassBolt ? "vert_strike.ao" : "zap_impact.ao"), .4, false);
                await PlaceMonsterMarker(player, id, boss, hit, strike, position);
            }
        }
    }
}
