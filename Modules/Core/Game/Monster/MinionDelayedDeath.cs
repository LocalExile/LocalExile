public static partial class Game
{
    // Catarina bloodline (Prolonged Servitude): damage cannot kill the owner's minions; the first time one would die it
    // stays at 1 Life and dies the stat's number of seconds later, even if it is healed meanwhile. The held minions of
    // every roster (golems, summons, reservation fighters) are kept here with their deadline; one pass ticks them.
    static readonly RuleTable<Player, Dictionary<GolemState.Golem, double>> HeldMinions = new();

    // Called right after any subtraction of a minion's life by damage, before the life output and the death check.
    internal static void MinionHeldAtOneLife(Player player, GolemState.Golem g, double now)
    {
        var m = g.Monster;
        if (m.Life > 1 || m.Dead) return;
        int seconds = GolemStat(g.Player, Stat.MinionsCannotBeKilledButDieXSecondsAfterReaching1Life);
        if (seconds <= 0) return;
        m.Life = 1;
        var held = HeldMinions.GetOrCreateValue(player);
        if (!held.TryAdd(g, now + seconds)) return;
        var due = HeldMinionSavesDue.GetOrCreateValue(player);
        if (player.Golems.All.GetValueOrDefault(g.Id) == g) due.Golems = true;
        else if (player.Summons.Fighters.GetValueOrDefault(g.Id) == g
            && player.Summons.Definitions.GetValueOrDefault(g.Id)?.Persistent == true
            && player.Summons.Until.TryGetValue(g.Id, out double until) && double.IsPositiveInfinity(until))
            due.Summons = true;
    }

    // A held minion dies with its area (it is left out of the saves), so a pending death never has to be carried over.
    static bool MinionHeld(Player player, GolemState.Golem g) =>
        HeldMinions.TryGetValue(player, out var held) && held.ContainsKey(g);

    // The next area restores the minions from the saves before the area left makes its own last save, so a newly held
    // minion leaves the saves at the roster's next tick.
    sealed class HeldMinionSaves { public bool Golems, Summons; }
    static readonly RuleTable<Player, HeldMinionSaves> HeldMinionSavesDue = new();

    static bool HeldMinionSaveDue(Player player, bool golems)
    {
        if (!HeldMinionSavesDue.TryGetValue(player, out var due)) return false;
        bool was = golems ? due.Golems : due.Summons;
        if (golems) due.Golems = false; else due.Summons = false;
        return was;
    }

    // A replacement (gem level change, reformed spectre) is the same minion: it keeps its pending death.
    static void MinionHoldCarry(Player player, GolemState.Golem from, GolemState.Golem to)
    {
        if (!HeldMinions.TryGetValue(player, out var held) || !held.Remove(from, out double at)) return;
        held[to] = at;
    }

    static bool MinionInRoster(Player player, GolemState.Golem g) =>
        player.Golems.All.GetValueOrDefault(g.Id) == g || player.Reservations.Fighters.GetValueOrDefault(g.Id) == g
        || player.Summons.Fighters.GetValueOrDefault(g.Id) == g;

    static void MinionDelayedDeathsLocked(Player player, double now)
    {
        // While the player leaves or closes, the saves still have to see which minions are held.
        if (player.LeavingArea || player.Closed) return;
        if (!HeldMinions.TryGetValue(player, out var held) || held.Count == 0) return;
        List<(GolemState.Golem G, bool Die)>? due = null;
        foreach (var (g, at) in held)
        {
            if (g.Monster.Dead || !MinionInRoster(player, g)) (due ??= []).Add((g, false));
            else if (now >= at && GolemCurrent(player, g)) (due ??= []).Add((g, true));
        }
        if (due is null) return;
        foreach (var (g, die) in due)
        {
            held.Remove(g);
            if (!die) continue;
            g.Monster.Life = 0;
            GolemDieLocked(player, g, now);
        }
    }
}
