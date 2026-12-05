using GameServer.Core.World;
using static Game;
using static Program;

public static partial class MapStrongboxes
{
    const string GhostNovaDaemon = "Metadata/Monsters/Daemon/GodmodeGhostNovaDaemon";
    const string GhostNovaSkill = "GodmodeGhostProjectileBlack";
    /// <summary>ESTIMATED: how far a ghost nova projectile flies and how wide it hits (cells); the client gives neither.</summary>
    const double GhostNovaReach = 40, GhostNovaWidth = 3;

    /// <summary>One cast of the Final Gasp ghost's nova (<see cref="MapFinalGasp"/>): daemon 6705 shows skill GE 2797 at
    /// <paramref name="at"/>, and after its cast time the 8 projectile lines hit the players on them with the skill's
    /// physical damage; the daemon then goes. The projectiles themselves are drawn by the client from the skill.</summary>
    internal static async Task CastGhostNova(Player player, (int X, int Y) at)
    {
        var instance = player.Instance;
        var area = player.Area;
        uint shown = 0;
        SpawnedMonster? daemon = null;
        bool Current() => shown != 0 && daemon is not null && ReferenceEquals(area.Monsters.GetValueOrDefault(shown), daemon);
        try
        {
            var catalog = SkillsFor(player);
            int row = catalog.EffectRow(GhostNovaSkill);
            if (row < 0 || Monsters.Find(GhostNovaDaemon) is not { Supported: true } variety) return;
            var packet = BossKits.AttackFor(player, variety, (byte)Math.Clamp(AreaLevel(player), 1, 100), row, 0x4000).Damage;
            double cast = Math.Max(0.1, catalog.CastMs(row) / 1000.0);
            shown = await Show(player, GhostNovaDaemon, row, at);
            if (shown == 0) return;
            daemon = area.Monsters.GetValueOrDefault(shown);
            if (daemon is null) return;
            await AreaDelay(player, cast);
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance) || !Current()) return;
            await EndAction(player, shown);
            if (packet.IsZero) return;
            foreach (var target in PlayersNear(player, at, GhostNovaReach).ToArray())
            {
                var pos = target.Walk.Position(AreaTime(target));
                double dx = pos.X - at.X, dy = pos.Y - at.Y;
                if (!OnGhostNovaLine(dx, dy)) continue;
                await HitPlayers(player, pos, 1, DamageType.Physical, packet);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[map-content] final gasp nova failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try { if (Current() && !player.Closed && !player.LeavingArea) RemoveDaemon(player, shown); }
            catch (Exception ex) { Console.WriteLine($"[map-content] final gasp nova cleanup failed: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    /// <summary>Whether an offset from the caster lies on one of the nova's 8 evenly spread lines (ESTIMATED: the first line
    /// points along +X, the client's own spread is not read).</summary>
    internal static bool OnGhostNovaLine(double dx, double dy)
    {
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance > GhostNovaReach) return false;
        if (distance <= GhostNovaWidth) return true;
        double step = Math.PI / 4, angle = Math.Atan2(dy, dx);
        double off = Math.Abs(angle - Math.Round(angle / step) * step);
        return distance * Math.Sin(off) <= GhostNovaWidth;
    }
}
