using GameServer.Core;
using static Game;

internal static class HeavyGuardStampede
{
    internal const int Summon = 3443;
    const int Daemon = 7726, Stampede = 10423;
    const double WaveSeconds = .570, WaveInterval = .075, WaveWidth = 10;

    internal static Task Arm(Player player, uint id, (int X, int Y) origin, (int X, int Y) aim)
    {
        var area = player.Area;
        var instance = player.Instance;
        if (!area.Monsters.TryGetValue(id, out var body) || body.Variety is not { Row: Daemon } variety
            || ClientTables.TableOrNull("GeometryTrigger")?.Row(14) is not { } trigger
            || trigger.Int("GrantedEffect") != Stampede
            || ClientTables.TableOrNull("EffectDrivenSkill")?.Row(9) is not { } shape
            || shape.Int("__col0") != 10) return Task.CompletedTask;

        var direction = GroundSlamWave.Direction(origin, aim);
        double heading = Math.Atan2(direction.Y, direction.X);
        double length = shape.Int("__col18") * body.Effects.AreaScaleFactor;
        int[] variants = [.. shape.Ints("Animation")];
        if (length <= 0 || variants.Length == 0) return Task.CompletedTask;
        var hit = BossKits.AttackFor(player, variety, body.Level, Stampede, 0)
            with { Effect = Stampede, Spell = true };
        double until = AreaTime(player) + trigger.Int("__col4") / 1000d;
        SendAfter(player, .05, AwaitContact);
        return Task.CompletedTask;

        bool Present(Player peer) => ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area)
            && !peer.Closed && !peer.LeavingArea;
        IEnumerable<Player> Viewers() => instance.Presence.PlayersExcept(player.Id).Prepend(player).Where(Present);
        bool Current(Player viewer) => MonsterPresent(viewer, id, body);

        bool InStrip((int X, int Y) point, double start, double end, double width)
        {
            double x = point.X - origin.X, y = point.Y - origin.Y;
            double along = x * direction.X + y * direction.Y;
            return along >= start && along <= end && Math.Abs(x * direction.Y - y * direction.X) <= width / 2;
        }

        async Task AwaitContact()
        {
            if (Viewers().FirstOrDefault() is not { } viewer || !Current(viewer)) return;
            double now = AreaTime(viewer);
            if (now > until) return;
            if (!Viewers().Any(peer => InStrip(peer.Walk.Position(now), 0, trigger.Int("__col7"), trigger.Int("__col8"))))
            {
                SendAfter(viewer, .05, AwaitContact);
                return;
            }

            var visuals = new List<CampaignBossHelpers.TimedEffect>();
            int art = variants[AreaRng(viewer).Next(variants.Length)];
            if (ClientTables.TableOrNull("MiscAnimated")?.Row(art)?.TextOrNull("AOFile") is { } model)
                await CampaignBossHelpers.SpawnTimedEffect(viewer, visuals, origin, model, now + WaveSeconds + .12,
                    (float)body.Effects.AreaScaleFactor, (float)heading);
            var contacts = new HashSet<uint>();
            double width = WaveWidth * body.Effects.AreaScaleFactor;
            double covered = 0;
            int slice = 1;
            SendAfter(viewer, WaveInterval, Sample);

            async Task Sample()
            {
                if (Viewers().FirstOrDefault() is not { } observer) return;
                if (Current(observer))
                {
                    double elapsed = Math.Min(WaveSeconds, slice * WaveInterval);
                    double reach = length * elapsed / WaveSeconds;
                    foreach (var peer in Viewers())
                        await ArenaHazards.Hit(peer, id, body, hit, point => InStrip(point, covered, reach, width),
                            () => Current(observer), 1, true, true, contacts.Add);
                    covered = reach;
                    if (elapsed < WaveSeconds)
                    {
                        slice++;
                        SendAfter(observer, Math.Min(WaveInterval, WaveSeconds - elapsed), Sample);
                        return;
                    }
                }
                SendAfter(observer, .12, () => Viewers().FirstOrDefault() is { } peer
                    ? CampaignBossHelpers.ClearAllEffects(peer, visuals) : Task.CompletedTask);
            }
        }
    }
}
