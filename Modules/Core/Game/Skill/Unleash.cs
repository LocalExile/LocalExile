public static partial class Game
{
    sealed class SealProgress(SupportedGem source, double now, double perSecond)
    {
        public readonly SupportedGem Source = source;
        public double At = now;
        public double PerSecond = perSecond;
        public double Stored;
    }

    static readonly Store<Player, Dictionary<ushort, SealProgress>> Seals = new();

    static void RemoveMissingSealSources(Player player, IEnumerable<ushort> ids)
    {
        if (!Seals.TryGetValue(player, out var tracked)) return;
        lock (tracked)
            foreach (ushort missing in tracked.Keys.Except(ids).ToArray()) tracked.Remove(missing);
    }

    /// <summary>Damage multiplier for one release of an Unleash-supported spell cast, including Oshabi's
    /// The Primal Owl (+5% more damage per reoccurrence).</summary>
    public static double UnleashReoccurrenceMore(double baseReoccurrenceMore, int release, int seals, int perReoccurrencePct) =>
        release > 0 && release <= seals
            ? baseReoccurrenceMore * Math.Max(0, 1 + (long)release * perReoccurrencePct / 100d)
            : 1;

    public static int UnleashSeals(Player player, ushort id, SupportedGem source, double now, bool spend = false)
    {
        int cap = GolemStat(source.Stats, Stat.SupportAnticipationRapidFireCount);
        int milliseconds = GolemStat(source.Stats, Stat.SupportAnticipationChargeGainIntervalMs);
        if (!source.RequirementsMet || cap <= 0 || milliseconds <= 0)
        {
            if (Seals.TryGetValue(player, out var old))
                lock (old) old.Remove(id);
            return 0;
        }
        var playerStats = CharacterPlayerStats(player);
        cap = (int)Math.Clamp((long)cap + GolemStat(playerStats, Stat.SupportAnticipationRapidFireCount), 0, int.MaxValue);
        const uint frequency = Stat.SupportAnticipationChargeGainFrequencyPlusPct;
        double rate = Math.Max(0, 1 + ((long)GolemStat(playerStats, frequency) + GolemStat(source.Stats, frequency)) / 100d);
        var tracked = Seals.GetOrCreateValue(player);
        lock (tracked)
        {
            double perSecond = 1000d * rate / milliseconds;
            if (!tracked.TryGetValue(id, out var progress) || !SameTriggerSource(progress.Source, source))
                tracked[id] = progress = new(source, now, perSecond);
            progress.Stored = Math.Min(cap, progress.Stored + Math.Max(0, now - progress.At) * progress.PerSecond);
            progress.At = Math.Max(now, progress.At);
            progress.PerSecond = perSecond;
            int count = (int)Math.Min(cap, Math.Floor(progress.Stored + 1e-9));
            if (spend && count > 0) progress.Stored = 0;
            return count;
        }
    }
}
