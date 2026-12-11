public static partial class Game
{
    // The client describes nearby without a number. Use the existing soul-feeding radius.
    const int TransfusionRadius = SoulEaterRadius;

    sealed class TransfusionSpend { public int Remainder; }
    static readonly RuleTable<Player, TransfusionSpend> TransfusionSpending = new();

    static void TransfusionOnLifePaidLocked(Player player, IReadOnlyDictionary<uint, int> skill, int paid, double now)
    {
        int threshold = skill.GetValueOrDefault(Stat.RandomNearbyMinionGainASoulEaterSoulOnXLifeSpent);
        if (threshold <= 0 || player.PlayerLife == 0 || player.LeavingArea) return;

        var spending = TransfusionSpending.GetValue(player, _ => new());
        long total = (long)spending.Remainder + paid;
        long souls = total / threshold;
        spending.Remainder = (int)(total % threshold);
        if (souls == 0) return;

        var from = player.Walk.Position(now);
        // ReminderTextTransfusionNearbyMinion: prioritises the closest eligible minion not already at maximum Souls.
        var eligible = UtilityFighters(player)
            .Where(minion => GolemCurrent(player, minion)
                && minion.Definition.Kind is not (ItemHarbingerFamily or "DoedresEffigy" or MistyReflectionEffect)
                && SpectreGroundHex(minion.Definition.Kind) is null
                && (!player.Summons.Until.TryGetValue(minion.Id, out double until) || until > now)
                && (!player.Reservations.Until.TryGetValue(minion.Id, out until) || until > now)
                && (minion.DevouredSouls is not { } stored || stored.Stacks(now) < stored.Limit))
            .Select(minion => (Minion: minion, Distance: Dist(from, minion.Monster.Walk.Position(now))))
            .Where(entry => entry.Distance <= TransfusionRadius)
            .OrderBy(entry => entry.Distance).ThenBy(entry => entry.Minion.Id)
            .Select(entry => entry.Minion).ToList();
        for (int index = 0; souls > 0 && index < eligible.Count;)
        {
            var recipient = eligible[index];
            (recipient.DevouredSouls ??= new(nonPlayer: true)).Soul(now);
            souls--;
            if (PresentMinionDevouredSoulsLocked(player, recipient, now) >= recipient.DevouredSouls.Limit)
                index++;
        }
    }
}
