// Flask and leech recovery the client steps itself. The client's Life step (0x141e718c0) adds life/mana_recovery_per_minute
// / 60 times its own tick (about 120 a second) between the server's pool updates; with only the regeneration in those
// rates, a flask or leech reached the orb as the 33 ms pool updates alone and it filled in steps. The rates the client
// is given now carry the flask and leech recovery running this frame too, so it fills smoothly; the server's pool
// updates stay authoritative and correct whatever the prediction got wrong.
public static partial class Game
{
    sealed class PredictedRecoveryRates { public int Life, Mana; }
    static readonly RuleTable<Player, PredictedRecoveryRates> PredictedRecoveries = new();

    /// <summary>The flask and leech life and mana the client adds to its recovery rates (per minute; 0 when none).</summary>
    static (int Life, int Mana) PredictedRecovery(Player player) =>
        PredictedRecoveries.TryGetValue(player, out var rates) ? (rates.Life, rates.Mana) : (0, 0);

    /// <summary>The recovery step's flask and leech amounts, converted to per-minute rates:
    /// whether they changed enough from what the client was last given to send them again.</summary>
    static bool UpdatePredictedRecovery(Player player, double lifePerSecond, double manaPerSecond)
    {
        static int Rate(double perSecond) => perSecond > 0 ? (int)Math.Min(int.MaxValue, Math.Round(perSecond * 60)) : 0;
        int life = Rate(lifePerSecond), mana = Rate(manaPerSecond);
        if (!PredictedRecoveries.TryGetValue(player, out var rates))
        {
            if (life == 0 && mana == 0) return false;
            rates = PredictedRecoveries.GetOrCreateValue(player);
        }
        static bool Moved(int was, int now) => (was == 0) != (now == 0) || Math.Abs(now - was) > Math.Max(30, was / 20);
        if (!Moved(rates.Life, life) && !Moved(rates.Mana, mana)) return false;
        (rates.Life, rates.Mana) = (life, mana);
        return true;
    }

    /// <summary>The client's life and mana recovery rates: the character's own (Petrified Blood's blocked life at 0)
    /// with the flask and leech recovery added.</summary>
    static Task SendPredictedRecovery(Player player) => SendWorldRecord(player, player.Id, [], null, atGate: () =>
    {
        if (player.Closed || player.LeavingArea || player.RageRetired) return null;
        var stats = CharacterPlayerStats(player);
        PlayerStatsUpdateAtGate(player, [(Stat.LifeRecoveryPerMinute, stats.GetValueOrDefault(Stat.LifeRecoveryPerMinute)),
            (Stat.ManaRecoveryPerMinute, stats.GetValueOrDefault(Stat.ManaRecoveryPerMinute))]);
        return null;
    });
}
