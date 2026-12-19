/// <summary>The ambient source of the recovery work running now, for <see cref="GameEvents.PlayerRecovered"/>. <see cref="Enter"/>
/// sets it until the returned scope is disposed (restoring the previous one); <see cref="AsyncLocal{T}"/> carries it into awaits
/// and tasks started inside. Outside any scope it reads "other".</summary>
public static class RecoverySourceScope
{
    static readonly AsyncLocal<string?> current = new();

    /// <summary>The recovery source in effect: "regen", "leech", "recoup", "onHit", "onKill", "onBlock", "flask", "esRecharge",
    /// "skill", or "other" outside any scope.</summary>
    public static string Current => current.Value ?? "other";

    /// <summary>Source of a pool change whose recovery its caller reports with <see cref="RecoveryReport.Split"/>;
    /// <see cref="RecoveryReport.Pool"/> skips it.</summary>
    public const string Suppressed = "\0suppressed";

    public static IDisposable Enter(string source)
    {
        var previous = current.Value;
        current.Value = source;
        return new Restore(previous);
    }

    /// <summary>Enters <see cref="Suppressed"/>: the nested pool changes are not reported on their own.</summary>
    public static IDisposable Suppress() => Enter(Suppressed);

    sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }
}

/// <summary>Reports a pool's recovery to mods. Callers pass the pool's value before and after the change and the amount the
/// recovery attempted to add; the report is skipped entirely when no mod subscribes to <see cref="GameEvents.PlayerRecovered"/>.</summary>
public static class RecoveryReport
{
    /// <summary>Reports a recovery of <paramref name="pool"/> ("life", "mana", "energyShield") from <paramref name="before"/> to
    /// <paramref name="after"/>. <paramref name="attempted"/> is the recovery asked for; the part past the maximum is wasted.</summary>
    public static void Pool(Player player, string pool, string source, uint before, uint after, double attempted)
    {
        if (GameEvents.PlayerRecovered.Snapshot.IsEmpty || source == RecoverySourceScope.Suppressed) return;
        int amount = after > before ? (int)Math.Min(int.MaxValue, after - before) : 0;
        int wasted = attempted > 0 ? (int)Math.Clamp(Math.Floor(before + attempted) - after, 0, int.MaxValue) : 0;
        if (amount == 0 && wasted == 0) return;
        GameEvents.RunPlayerRecovered(player, pool, source, amount, wasted, player.Frames.Now(player));
    }

    /// <summary>Reports one pool change made of several recovery sources (regeneration, leech, recoup, ...) that a tick applies
    /// together. The gain is the pool's rise plus <paramref name="spent"/> (what the same tick subtracted for costs and drains, so
    /// spending does not hide recovery), capped at the total asked. When the pool ends at <paramref name="cap"/>, the rest of the
    /// asked is wasted. Gain and waste are shared out by each part's amount (largest part takes the rounding remainder), and one
    /// <see cref="GameEvents.PlayerRecovered"/> is raised per part with anything gained or wasted. Parts with no amount are ignored.</summary>
    public static void Split(Player player, string pool, uint before, uint after, uint cap, double spent,
        ReadOnlySpan<(string Source, double Amount)> parts)
    {
        if (GameEvents.PlayerRecovered.Snapshot.IsEmpty) return;
        double asked = 0;
        int largest = -1;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Amount <= 0) continue;
            asked += parts[i].Amount;
            if (largest < 0 || parts[i].Amount > parts[largest].Amount) largest = i;
        }
        if (largest < 0) return;
        double gain = Math.Clamp(after - (double)before + spent, 0, asked);
        double wasted = after >= cap ? asked - gain : 0;
        Span<int> gained = stackalloc int[parts.Length];
        Span<int> lost = stackalloc int[parts.Length];
        Share(parts, asked, (int)Math.Round(gain), largest, gained);
        Share(parts, asked, (int)Math.Round(wasted), largest, lost);
        double now = player.Frames.Now(player);
        for (int i = 0; i < parts.Length; i++)
            if (gained[i] != 0 || lost[i] != 0)
                GameEvents.RunPlayerRecovered(player, pool, parts[i].Source, gained[i], lost[i], now);
    }

    /// <summary>Shares <paramref name="total"/> by each part's amount, rounding each share; the largest part takes the remainder.</summary>
    static void Share(ReadOnlySpan<(string Source, double Amount)> parts, double asked, int total, int largest, Span<int> shares)
    {
        int given = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            shares[i] = parts[i].Amount > 0 && asked > 0 ? (int)Math.Round(total * parts[i].Amount / asked) : 0;
            given += shares[i];
        }
        shares[largest] = Math.Max(0, shares[largest] + total - given);
    }
}
