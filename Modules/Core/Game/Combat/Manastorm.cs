/// <summary>
/// Manastorm: "When you Cast a Spell, Sacrifice all Mana to gain Added Maximum Lightning Damage equal to #% of
/// Sacrificed Mana for 4 seconds" (DrainAllManaLightningDamageUnique__1, stat
/// on_cast_lose_all_mana_gain_%_as_maximum_lightning_damage_for_4_seconds). A manual spell cast takes the rest of the
/// player's Mana and starts an effect of its own; while effects run only the strongest one counts. The effect is not a
/// buff, so buff effect does not scale it, and it stays after the shield comes off. The sacrificed Mana is not Mana
/// spent. The percentage comes from the item, so a legacy 25% roll works with a current 50% one.
/// </summary>
static partial class Game
{
    const double ManastormSeconds = 4;

    sealed record ManastormSurge(GameArea Area, int Epoch, double Until, long MaximumLightning);
    static readonly RuleTable<Player, List<ManastormSurge>> ManastormSurges = new();

    /// <summary>Whether this cast is one the shield answers: a spell the player casts, not a trigger, a trap, a mine
    /// or a totem.</summary>
    static bool ManastormCountsAsSpellCast(Player player, bool spell, bool triggered, bool placed, ushort skillId) =>
        spell && !triggered && !placed && !IsTotemSkill(player, skillId)
        && PlayerStatValues(player).GetValueOrDefault(Stat.OnCastLoseAllManaGainPctAsMaximumLightningDamageFor4Seconds) > 0;

    /// <summary>Sacrifices the rest of the player's Mana for a spell it casts. True when Mana was taken, so the caller
    /// sends the pool.</summary>
    static bool SacrificeManaForManastormLocked(Player player)
    {
        int percent = PlayerStatValues(player).GetValueOrDefault(Stat.OnCastLoseAllManaGainPctAsMaximumLightningDamageFor4Seconds);
        if (percent <= 0 || player.PlayerMana == 0) return false;
        uint sacrificed = player.PlayerMana;
        player.PlayerMana = 0;
        long maximum = (long)sacrificed * percent / 100;
        double now = AreaTime(player);
        var surges = ManastormSurges.GetOrCreateValue(player);
        lock (surges)
        {
            surges.RemoveAll(s => s.Until <= now || !ReferenceEquals(s.Area, player.Area) || s.Epoch != player.ProjectileEpoch);
            if (maximum > 0) surges.Add(new(player.Area, player.ProjectileEpoch, now + ManastormSeconds, maximum));
        }
        Note($"Manastorm sacrifices {sacrificed} Mana for {maximum} added maximum Lightning Damage for {ManastormSeconds:0} seconds");
        if (maximum <= 0) return true;
        MarkPlayerStats(player, PlayerStatStep.Manastorm);
        PresentStats(player);
        PresentIn(player, ManastormSeconds);
        return true;
    }

    /// <summary>The added maximum Lightning Damage of the strongest running effect, 0 when none runs.</summary>
    static long ManastormAddedMaximumLightningLocked(Player player, double now)
    {
        if (!ManastormSurges.TryGetValue(player, out var surges) || player.PlayerLife == 0) return 0;
        long best = 0;
        double soonest = double.PositiveInfinity;
        lock (surges)
        {
            surges.RemoveAll(s => s.Until <= now || !ReferenceEquals(s.Area, player.Area) || s.Epoch != player.ProjectileEpoch);
            foreach (var surge in surges)
            {
                if (surge.MaximumLightning > best) best = surge.MaximumLightning;
                if (surge.Until < soonest) soonest = surge.Until;
            }
        }
        if (double.IsFinite(soonest)) StatsChangeIn(soonest - now);
        return best;
    }

    static void ClearManastormOnDeath(Player player)
    {
        if (!ManastormSurges.TryGetValue(player, out var surges)) return;
        lock (surges) surges.Clear();
    }
}
