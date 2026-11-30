using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const string IllusoryWarpEffect = "IllusoryWarp";

    static (int X, int Y)? IllusoryWarpLanding(Player player, (int X, int Y) from, (int X, int Y) aim)
    {
        // MerveilWarp's native ground admission (0x141c07570): clamp to 75 cells, require a walkable
        // endpoint and a clear layer-1 sight line. Its two endpoints need no connected walking path.
        if (aim.X < 0 || aim.Y < 0) return null;
        var landing = aim == from ? from : InstantLocationSkill.Endpoint(from, ((uint)aim.X, (uint)aim.Y), 0, 0, 75);
        if (landing is not { } to || !player.Layout.WalkableFor(to.X, to.Y, 0) || player.Barrier.Contains(to)) return null;
        var sight = player.Layout.Sight;
        foreach (var cell in ClientPathfinder.Line(from, to))
            if (player.SightBarrier.Contains(cell) || sight is not null && sight(cell.X, cell.Y) < 1) return null;
        return to;
    }

    static bool ScheduleIllusoryWarp(Player player, ushort skillId, int effect, (int X, int Y) aim, int castMs,
        double? swingAt, Func<bool> current)
    {
        var source = CaptureGemSourceLifetimeLocked(player, skillId, effect);
        if (source is null) return false;
        var lifetime = CombatLifetime;
        var session = ProjectilesFor(player);
        bool Current() => session.Active && ReferenceEquals(lifetime, CombatLifetime) && current()
            && !player.Paused && player.PendingTransfer is null
            && GemSourceLifetimeCurrentLocked(player, skillId, effect, source);
        double contact = (swingAt ?? AreaTime(player)) + castMs / 1000d
            * Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject);
        session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(contact)), () =>
        {
            if (!Current()) return;
            var from = player.Walk.Position(ProjectileWorldTime(player));
            if (IllusoryWarpLanding(player, from, aim) is not { } landing) return;
            var own = SupportedSkill(player, skillId).Stats;
            var stats = CharacterPlayerStats(player);
            var area = SkillAreaStats(player, own, effect, stats);
            int radius = SkillArea.Radius(16, area.GetValueOrDefault, spell: true);
            double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                stat => GolemStat(stats, stat), own.GetValueOrDefault);
            session.Enqueue(async () =>
            {
                if (await CommitTravelLanding(player, landing, Current) is not { } departure) return;
                using var mutation = ProjectileMutation(player, advance: false);
                if (!session.Active || player.Closed || player.LeavingArea || player.PendingTransfer is not null) return;
                PlaceSkillChillingGroundLocked(player, departure, radius, duration, area);
                if (departure != landing) PlaceSkillChillingGroundLocked(player, landing, radius, duration, area);
            });
        });
        return true;
    }
}
