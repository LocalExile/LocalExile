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
        if (!area.Monsters.TryGetValue(id, out var body) || body.Variety is not { Row: Daemon } variety)
            return Task.CompletedTask;

        var daemon = StagedAttack.Body(player, id, body);
        if (ClientTables.TableOrNull("GeometryTrigger")?.Row(14) is not { } trigger
            || trigger.Int("GrantedEffect") != Stampede
            || ClientTables.TableOrNull("EffectDrivenSkill")?.Row(9) is not { } shape
            || shape.Int("__col0") != 10)
        {
            daemon.Dispose();
            return Task.CompletedTask;
        }

        var direction = GroundSlamWave.Direction(origin, aim);
        double heading = Math.Atan2(direction.Y, direction.X);
        double length = shape.Int("__col18") * body.Effects.AreaScaleFactor;
        int[] variants = [.. shape.Ints("Animation")];
        if (length <= 0 || variants.Length == 0)
        {
            daemon.Dispose();
            return Task.CompletedTask;
        }
        var hit = BossKits.TriggeredHit(player, body, variety, Stampede)
            with { Spell = true };
        // The summon has no expiry of its own. Keep it through the trigger window
        // and allow a wave started on the final frame to finish.
        double window = trigger.Int("__col4") / 1000d;
        double until = AreaTime(player) + window;
        daemon.ExpireAfter(player, window + WaveSeconds + .12);
        StagedAttack.After(player, .05, AwaitContact);
        return Task.CompletedTask;

        bool Present(Player peer) => ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area)
            && !peer.Closed && !peer.LeavingArea && peer.PendingTransfer is null && !peer.RageRetired;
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
            if (!instance.PlayersSnapshot.Any(peer => StagedAttack.Eligible(peer, instance)
                && InStrip(peer.Walk.Position(now), 0, trigger.Int("__col7"), trigger.Int("__col8"))))
            {
                StagedAttack.After(viewer, .05, AwaitContact);
                return;
            }

            var visuals = new List<CampaignBossHelpers.TimedEffect>();
            int art = variants[AreaRng(viewer).Next(variants.Length)];
            if (ClientTables.TableOrNull("MiscAnimated")?.Row(art)?.TextOrNull("AOFile") is { } model)
                await CampaignBossHelpers.SpawnTimedEffect(viewer, visuals, origin, model, now + WaveSeconds + .12,
                    (float)body.Effects.AreaScaleFactor, (float)heading);
            StagedAttack.Effects(area, visuals).ExpireAfter(viewer, WaveSeconds + .12);
            var contacts = new HashSet<uint>();
            double width = WaveWidth * body.Effects.AreaScaleFactor;
            double covered = 0;
            int slice = 1;
            StagedAttack.After(viewer, WaveInterval, Sample);

            async Task Sample()
            {
                if (Viewers().FirstOrDefault() is not { } observer) return;
                if (Current(observer))
                {
                    double elapsed = Math.Min(WaveSeconds, slice * WaveInterval);
                    double reach = length * elapsed / WaveSeconds;
                    await StagedAttack.HitPlayers(instance, id, body, hit, point => InStrip(point, covered, reach, width),
                        () => Current(observer), contacts.Add);
                    covered = reach;
                    if (elapsed < WaveSeconds)
                    {
                        slice++;
                        StagedAttack.After(observer, Math.Min(WaveInterval, WaveSeconds - elapsed), Sample);
                        return;
                    }
                }
            }
        }
    }
}
