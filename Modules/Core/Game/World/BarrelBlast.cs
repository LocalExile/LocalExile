using GameServer.Core;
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
    internal static async Task BarrelBlast(Player player, (int X, int Y) at)
    {
        try
        {
            var catalog = SkillsFor(player);
            int row = catalog.EffectRow("BarrelExplosion");
            if (row < 0) return;
            var native = GolemData.Skill(catalog, row, AreaLevel(player));
            var packet = Packet(native.Stats, "secondary").Scale(native.Multiplier);
            await AreaDelay(player, BarrelBlastDelaySeconds);
            if (player.Closed || player.LeavingArea) return;
            int hit = PlayersNear(player, at, BarrelBlastRadius).Count();
            await HitPlayers(player, at, BarrelBlastRadius, DamageType.Fire, packet);
            Console.WriteLine($"[map-content] barrel blast at {at.X},{at.Y}: level {native.Level}, hit {packet}, players hit {hit}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[map-content] barrel blast failed: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
