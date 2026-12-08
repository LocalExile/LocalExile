using static Game;
using static Program;

internal static class ObasTrial
{
    internal const string Area = "MapWorldsTortureChamberUnique";
    const byte Ruleset = 9;
    internal const ushort Doomed = 270;
    const ushort Decapitated = 342;
    static readonly Dictionary<uint, int> DoomStats = [];
    static readonly Dictionary<uint, int> DecapitationStats = new() { [Stat.ObaDecapitated] = 1 };
    internal static bool Enabled(Player player) => player.Layout.Id == Area
        && (NativeAreaRule(player.Layout.Hash, Stat.MapObasTrial) > 0
            || MapModsOf(player)?.Get(Stat.MapObasTrial) > 0);

    public static (byte Row, byte? PreloadGroup)? AreaRuleset(Player player) =>
        Enabled(player) ? (Ruleset, null) : null;

    static bool CanAffect(Player player) => player.PlayerLife > 0 && !player.Closed
        && !player.LeavingArea && !player.Paused && !InGracePeriod(player);

    internal static async Task Warn(Player player, double remaining)
    {
        if (CanAffect(player) && !HasPlayerDebuff(player, Doomed))
            await AddPlayerDebuff(player, Doomed, player.Id, DoomStats, remaining, endsOnDeath: true);
    }

    internal static async Task Kill(Player player, InstanceState instance, bool native, Func<bool> safe)
    {
        if (safe() || !CanAffect(player)) return;
        if (native && !HasPlayerDebuff(player, Decapitated))
            await AddPlayerDebuff(player, Decapitated, player.Id, DecapitationStats, 1);
        int? epoch = null;
        await SendWorldRecord(player, player.Id, [], null, atGate: () =>
        {
            using var mutation = ProjectileMutation(player, advance: false);
            if (!CurrentGameWork || !ReferenceEquals(player.Instance, instance) || safe() || !CanAffect(player)) return null;
            epoch = player.IncomingHitEpoch;
            player.PlayerLife = 0;
            player.EnergyShield.Empty();
            return PlayerLifeUpdate(player);
        });
        if (epoch is not int deathEpoch) return;
        await SendPlayerEnergyShield(player);
        await PlayerDiedAtEpoch(player, "Oba's Cursed Trove", deathEpoch);
    }
}
