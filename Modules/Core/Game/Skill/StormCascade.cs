using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string StormCascadeEffect = "StormCascadeTriggered";
    const string StormCascadeMod = "LocalGrantsStormCascadeOnAttackUnique__1";

    static bool IsStormCascadeGrant(WornGrantedSkills.Grant grant) =>
        grant.EffectId == StormCascadeEffect && grant.ModId == StormCascadeMod;

    static void TriggerStormCascade(Player player, (int X, int Y) aim)
    {
        if (!CurrentGameWork || player.Closed || player.Paused || player.LeavingArea
            || player.PendingTransfer is not null || player.PlayerLife == 0) return;
        // The cached native grants avoid inspecting skill supports or building stats for other attackers.
        var worn = AllWornGrantedSkillsOf(player);
        bool hasCascade = false;
        for (int i = 0; i < worn.Count; i++)
            if (IsStormCascadeGrant(worn[i])) { hasCascade = true; break; }
        if (!hasCascade || InTown(player)) return;

        using var mutation = ProjectileMutation(player, advance: false);
        foreach (var source in PlayerSkillSourcesLocked(player))
        {
            if (!source.Active || source.WornGrant is not { } grant || !IsStormCascadeGrant(grant)) continue;
            var gem = SupportedSkill(player, source.Id);
            if (!gem.RequirementsMet || gem.Stats.GetValueOrDefault(Stat.CastOnAttackUsePct) <= 0
                || CaptureGemSourceLifetimeLocked(player, source.Id, source.Effect) is not { } lifetime) continue;

            var from = player.Walk.Position(ProjectileWorldTime(player));
            if (from == aim)
            {
                double angle = AreaRng(player).NextDouble() * Math.Tau;
                aim = (from.X + (int)Math.Round(100 * Math.Cos(angle)), from.Y + (int)Math.Round(100 * Math.Sin(angle)));
            }

            var session = ProjectilesFor(player);
            if (TryReleaseStoredItemSpell(player, session, new(new(source.Id, gem), lifetime), aim, "Storm Cascade",
                announce: true)) return;
        }
    }

    public sealed partial class ProjectileSession
    {
        // Upheaval's 3.29.3c action (141b282f0, 141b28470 and 141b28c60) spreads its bursts
        // across count × radius / 1.15 grid cells. The first is one segment ahead of the caster.
        void ScheduleStormCascade((int X, int Y) from, (int X, int Y) aim, int count, int radius,
            Func<bool> current, Action<(int X, int Y), int> hit)
        {
            if (count <= 0 || radius <= 0) return;
            var direction = GroundSlamWave.Direction(from, aim);
            if (direction == default) return;
            static int Cell(double value) => (int)Math.Floor(value + .5);
            int reach = Cell(count * radius / 1.15);
            int dx = Cell(reach * direction.X), dy = Cell(reach * direction.Y);
            (int X, int Y) Centre(int step) =>
                (from.X + Cell((double)dx * step / count), from.Y + Cell((double)dy * step / count));
            bool Blocked(int x, int y) => Wall(x, y)
                || blocking is null && Player.Layout.Sight is { } sight && sight(x, y) == 0;
            TerrainContact? Obstruction((int X, int Y) a, (int X, int Y) b) =>
                ProjectileGeometry.TraceGrid(new(a.X, a.Y), new(b.X, b.Y), Blocked);

            // The native action shortens its first segment to the obstacle and distributes the bursts on that path.
            if (Obstruction(from, Centre(1)) is { } blocked)
            {
                double fraction = Math.Max(0, blocked.Fraction / count - .5 / Math.Max(1, reach));
                dx = (int)(dx * fraction);
                dy = (int)(dy * fraction);
                if (dx == 0 && dy == 0) return;
            }

            var previous = from;
            bool advancing = true;
            long started = Runtime.Now;
            for (int i = 1; i <= count; i++)
            {
                var point = Centre(i);
                var segmentStart = previous;
                previous = point;
                int index = i;
                ScheduleContact(started + ProjectileRuntime.Time((i - 1) * .1), () => advancing && current(), () =>
                {
                    if (Obstruction(segmentStart, point) is not null)
                    {
                        advancing = false;
                        return;
                    }
                    if (ServerTrace.Skills) Console.WriteLine($"[storm-cascade] burst={index} at={point} radius={radius}");
                    hit(point, radius);
                });
            }
        }
    }
}
