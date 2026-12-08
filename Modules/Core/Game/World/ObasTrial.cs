using static Game;
using static Program;

internal static class ObasTrial
{
    internal const string Area = "MapWorldsTortureChamberUnique";
    const byte Ruleset = 9;
    const ushort Doomed = 270, Decapitated = 342;
    static readonly Dictionary<uint, int> DoomStats = [];
    static readonly Dictionary<uint, int> DecapitationStats = new() { [Stat.ObaDecapitated] = 1 };
    static readonly Store<InstanceState, Trial> Trials = new();

    internal sealed class Trial(double started, bool grouped)
    {
        public readonly double DoomAt = started + (grouped ? 360 : 540);
        public double DeathAt => DoomAt + 10;
        // Count transitions come from the shared population recount, after its spawn barrier.
        int population;
        public bool Cleared => Volatile.Read(ref population) == 2;
        public void UpdatePopulation(int remaining)
        {
            if (remaining > 0) Interlocked.CompareExchange(ref population, 1, 0);
            else Interlocked.CompareExchange(ref population, 2, 1);
        }
        public bool DoomedAt(double now) => !Cleared && now >= DoomAt;
    }

    static double Now => Environment.TickCount64 / 1000d;
    static bool Enabled(Player player) => player.Layout.Id == Area
        && (NativeAreaRule(player.Layout.Hash, Stat.MapObasTrial) > 0
            || MapModsOf(player)?.Get(Stat.MapObasTrial) > 0);

    public static (byte Row, byte? PreloadGroup)? AreaRuleset(Player player) =>
        Enabled(player) ? (Ruleset, null) : null;

    public static Task Enter(Player player)
    {
        if (Enabled(player) && player.Instance is { } instance)
            Trials.GetValue(instance, _ => new(Now, HumanPartyMembers(player) is { Count: > 1 }));
        return Task.CompletedTask;
    }

    public static void OnRemainingMonstersUpdated(Player player, int remaining)
    {
        if (player.Instance is not { } instance || !Enabled(player)) return;
        // The initial recount may precede PlayerEntered. Start the same instance timer in either path.
        Trials.GetValue(instance, _ => new(Now, HumanPartyMembers(player) is { Count: > 1 }))
            .UpdatePopulation(remaining);
    }

    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance || !Trials.TryGetValue(instance, out var trial)
            || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (trial.Cleared)
        {
            await RemoveTimedPlayerDebuff(player, Doomed);
            return;
        }

        double now = Now;
        if (!trial.DoomedAt(now) || InGracePeriod(player) || player.Paused) return;
        double remaining = trial.DeathAt - now;
        if (remaining > 0)
        {
            if (!HasPlayerDebuff(player, Doomed))
                await AddPlayerDebuff(player, Doomed, player.Id, DoomStats, remaining, endsOnDeath: true);
            return;
        }

        if (!HasPlayerDebuff(player, Decapitated))
            await AddPlayerDebuff(player, Decapitated, player.Id, DecapitationStats, 1);
        int? epoch = null;
        await SendWorldRecord(player, player.Id, [], null, atGate: () =>
        {
            using var mutation = ProjectileMutation(player, advance: false);
            if (!CurrentGameWork || !ReferenceEquals(player.Instance, instance) || trial.Cleared
                || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || player.Paused || InGracePeriod(player)) return null;
            epoch = player.IncomingHitEpoch;
            player.PlayerLife = 0;
            return PlayerLifeUpdate(player);
        });
        if (epoch is int deathEpoch) await PlayerDiedAtEpoch(player, "Oba's Cursed Trove", deathEpoch);
    }
}
