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
        var eligible = UtilityFighters(player).Where(minion => GolemCurrent(player, minion)
            && Dist(from, minion.Monster.Walk.Position(now)) <= TransfusionRadius
            && (!player.Summons.Until.TryGetValue(minion.Id, out double until) || until > now)
            && (!player.Reservations.Until.TryGetValue(minion.Id, out until) || until > now)
            && (minion.DevouredSouls is not { } stored || stored.Stacks(now) < stored.Limit)).ToList();
        while (souls-- > 0 && eligible.Count > 0)
        {
            int index = eligible.Count == 1 ? 0 : AreaRng(player).Next(eligible.Count);
            var recipient = eligible[index];
            (recipient.DevouredSouls ??= new()).Soul(now);
            if (PresentMinionDevouredSoulsLocked(player, recipient, now) >= recipient.DevouredSouls.Limit)
                eligible.RemoveAt(index);
        }
    }
}
