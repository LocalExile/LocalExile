using GameServer.Core;
using GameServer.Core.Diagnostics;
using GameServer.Core.World;
using static Game;
using static Program;

public static partial class MapStrongboxes
{
    /// <summary>The chests whose Chests.ModsKeys carry a mod that spawns the barrel explosion daemon (Mods ChestBarrelExplosion,
    /// MonsterMetadata <c>Metadata/Monsters/Daemon/ChestDaemonBarrelExplode</c>: Barrel1/2 and Barrel1old/2old).</summary>
    static readonly Lazy<HashSet<string>> BlastingChests = new(() =>
    {
        var mods = ClientTables.TableOrEmpty("Mods");
        return ClientTables.TableOrEmpty("Chests")
            .Where(row => row.Ints("ModsKeys").Any(k => mods.Row(k)?.TextOrNull("MonsterMetadata") == "Metadata/Monsters/Daemon/ChestDaemonBarrelExplode"))
            .Select(row => row.Text("Id") ?? "").ToHashSet(StringComparer.Ordinal);
    });

    internal static bool BarrelBlasts(string chestType) => BlastingChests.Value.Contains(chestType);

    /// <summary>ESTIMATED: no skill stat gives the barrel explosion's radius. 3.30 captures 201228/204225 (16 explosions): the
    /// player was hit at 10.0 cells and not at 15.3 cells or more.</summary>
    const int BarrelBlastRadius = 12;

    /// <summary>The daemon's hit lands 51 ms after the open frame in the capture.</summary>
    const double BarrelBlastDelaySeconds = 0.051;

    /// <summary>An exploding barrel's blast: the daemon's BarrelExplosion skill (GrantedEffects 5013, StatSet 5021:
    /// <c>secondary_</c> fire damage 5-8 at level 1) hits the players within <see cref="BarrelBlastRadius"/>. Monsters are
    /// not hit: in the captures no explosion hit a monster.</summary>
    internal static Task BarrelBlast(Player player, (int X, int Y) at)
    {
        var instance = player.Instance;
        var area = player.Area;
        var frames = player.Frames;
        return AreaFrames.Start(() => RunBarrelBlast(player, instance, area, frames, at));
    }

    static async Task RunBarrelBlast(Player player, InstanceState? instance, GameArea area, AreaFrames frames, (int X, int Y) at)
    {
        Player? Runner()
        {
            if (!CurrentGameWork) return null;
            bool Here(Player m) => !m.Closed && !m.LeavingArea && ReferenceEquals(m.Instance, instance) && ReferenceEquals(m.Area, area);
            if (Here(player)) return player;
            return frames.Players().FirstOrDefault(m => Here(m) && m.Connection.PlayerSent);
        }
        try
        {
            if (Runner() is not { } initial) return;
            var catalog = SkillsFor(initial);
            int row = catalog.EffectRow("BarrelExplosion");
            if (row < 0) return;
            var native = GolemData.Skill(catalog, row, AreaLevel(initial));
            var packet = Packet(native.Stats, "secondary").Scale(native.Multiplier);
            await AreaDelay(initial, BarrelBlastDelaySeconds);
            if (Runner() is not { } runner) return;
            int hit = PlayersNear(runner, at, BarrelBlastRadius).Count();
            await HitPlayers(runner, at, BarrelBlastRadius, DamageType.Fire, packet);
            if (hit > 0 || ServerTrace.Combat)
                Console.WriteLine($"[map-content] barrel blast at {at.X},{at.Y}: level {native.Level}, hit {packet}, players hit {hit}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[map-content] barrel blast failed: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
