using GameServer.Core.World;
using static Game;
using static Program;

public static partial class MapStrongboxes
{
    const string GhostNovaDaemon = "Metadata/Monsters/Daemon/GodmodeGhostNovaDaemon";
    const string GhostNovaSkill = "GodmodeGhostProjectileBlack";
    /// <summary>ESTIMATED: how far a ghost nova projectile flies and how wide it hits (cells); the client gives neither.</summary>
    const double GhostNovaReach = 40, GhostNovaWidth = 3;

    /// <summary>A ghost nova between its two halves: the daemon shown while the cast winds up, and when the hit lands.</summary>
    internal sealed record GhostNovaCast(uint Shown, SpawnedMonster Daemon, GameArea Area, InstanceState? Instance,
        (int X, int Y) At, DamagePacket Packet, double HitAt);

    /// <summary>Starts one cast of the Final Gasp ghost's nova (<see cref="MapFinalGasp"/>): daemon 6705 shows skill GE 2797 at
    /// <paramref name="at"/>. The owner calls <see cref="FinishGhostNova"/> at <see cref="GhostNovaCast.HitAt"/> (the area's
    /// time), so no task waits on the clock. Null when the skill or daemon is missing.</summary>
    internal static async Task<GhostNovaCast?> BeginGhostNova(Player player, (int X, int Y) at, double now)
    {
        try
        {
            var catalog = SkillsFor(player);
            int row = catalog.EffectRow(GhostNovaSkill);
            if (row < 0 || Monsters.Find(GhostNovaDaemon) is not { Supported: true } variety) return null;
            var packet = BossKits.AttackFor(player, variety, (byte)Math.Clamp(AreaLevel(player), 1, 100), row, 0x4000).Damage;
            double cast = Math.Max(0.1, catalog.CastMs(row) / 1000.0);
            var (area, instance) = (player.Area, player.Instance);
            SpawnedMonster? daemon = null;
            uint shown = await Show(player, GhostNovaDaemon, row, at, spawnedBody: body => daemon = body);
            if (shown == 0 || daemon is null) return null;
            return new(shown, daemon, area, instance, at, packet, now + cast);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[map-content] final gasp nova failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Ends a cast: with <paramref name="hit"/> the 8 projectile lines hit the players on them (each player once) with
    /// the skill's physical damage; the daemon then goes either way. <paramref name="player"/> is any live player of the area.</summary>
    internal static async Task FinishGhostNova(Player player, GhostNovaCast cast, bool hit)
    {
        var area = cast.Area;
        var instance = cast.Instance;
        bool Current() => ReferenceEquals(player.Area, area)
            && ReferenceEquals(area.Monsters.GetValueOrDefault(cast.Shown), cast.Daemon);
        try
        {
            if (hit && Current())
            {
                await EndAction(player, cast.Shown);
                if (Current() && !cast.Packet.IsZero)
                {
                    var hurt = new List<Player>();
                    foreach (var target in PlayersNear(player, cast.At, GhostNovaReach))
                    {
                        var pos = target.Walk.Position(AreaTime(target));
                        if (OnGhostNovaLine(pos.X - cast.At.X, pos.Y - cast.At.Y)) hurt.Add(target);
                    }
                    foreach (var target in hurt)
                        if (ReferenceEquals(target.Area, area))
                            await HitPlayer(instance, target, DamageType.Physical, cast.Packet);
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[map-content] final gasp nova failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try
            {
                // Through the area: a removal queued on this player would be lost if they left before it was published.
                DropDaemon(area, instance, cast.Shown, cast.Daemon, "Final Gasp nova daemon ends");
            }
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
