/// <summary>The ambient source of the recovery work running now, for <see cref="GameEvents.PlayerRecovered"/>. <see cref="Enter"/>
/// sets it until the returned scope is disposed (restoring the previous one); <see cref="AsyncLocal{T}"/> carries it into awaits
/// and tasks started inside. Outside any scope it reads "other".</summary>
public static class RecoverySourceScope
{
    static readonly AsyncLocal<string?> current = new();

    /// <summary>The recovery source in effect: "regen", "leech", "recoup", "onHit", "onKill", "onBlock", "flask", "esRecharge",
    /// "skill", or "other" outside any scope.</summary>
    public static string Current => current.Value ?? "other";

    public static IDisposable Enter(string source)
    {
        var previous = current.Value;
        current.Value = source;
        return new Restore(previous);
    }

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
        if (GameEvents.PlayerRecovered.Snapshot.IsEmpty) return;
        int amount = after > before ? (int)Math.Min(int.MaxValue, after - before) : 0;
        int wasted = attempted > 0 ? (int)Math.Clamp(Math.Floor(before + attempted) - after, 0, int.MaxValue) : 0;
        if (amount == 0 && wasted == 0) return;
        GameEvents.RunPlayerRecovered(player, pool, source, amount, wasted, player.Frames.Now(player));
    }
}
