using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>Zero-based slot index for the fifth flask slot.</summary>
    public const uint FifthFlaskSlotIndex = 4;

    /// <summary>Whether <paramref name="slot"/> is blocked by <see cref="Stat.CannotUseFlaskInFifthSlot"/>.</summary>
    public static bool IsFlaskSlotBlockedByAffix(uint slot, Func<uint, int> get) =>
        slot == FifthFlaskSlotIndex && get(Stat.CannotUseFlaskInFifthSlot) != 0;

    /// <summary>Applies global on-flask-use cleanses for <see cref="Stat.RemoveShockOnFlaskUse"/> and
    /// <see cref="Stat.FlasksDispelBurning"/> inside an accepted flask use.</summary>
    public static void ApplyCombatFlaskUseCleansesLocked(Player player, Func<uint, int> character, double now)
    {
        if (!double.IsFinite(now) || player.PlayerLife == 0) return;
        if (character(Stat.RemoveShockOnFlaskUse) != 0)
            player.ElementalAilments.RemoveOrProtectShock(now, 0);
        if (character(Stat.FlasksDispelBurning) != 0)
        {
            player.ElementalAilments.RemoveOrProtectIgnite(now, 0);
            EndFlameTouched(player, now);
        }
    }

    /// <summary>Applies <see cref="Stat.RecoverPctMaximumLifeOnManaFlaskUse"/> when the player uses a Mana Flask,
    /// respecting Vaal Pact (<see cref="LifeRecovery.NonLeechBlocked"/>) and Petrified Blood's non-flask cap.
    /// Returns the amount of Life recovered.</summary>
    public static uint ApplyRecoverMaxLifeOnManaFlaskUseLocked(Player player, bool isManaFlask, Func<uint, int> character) =>
        ApplyRecoverMaxLifeOnManaFlaskUseLocked(player, isManaFlask, character, 1);

    /// <summary>As above, with <paramref name="lifeShare"/> the part kept by the user after The Druggery's share.</summary>
    static uint ApplyRecoverMaxLifeOnManaFlaskUseLocked(Player player, bool isManaFlask, Func<uint, int> character,
        double lifeShare)
    {
        if (!isManaFlask || player.PlayerLife == 0 || player.PlayerMaxLife == 0
            || LifeRecovery.NonLeechBlocked(character) || lifeShare <= 0)
            return 0;
        int pct = character(Stat.RecoverPctMaximumLifeOnManaFlaskUse);
        if (pct <= 0) return 0;
        double carry = 0;
        uint before = player.PlayerLife;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, before,
            player.PlayerMaxLife * (pct / 100d) * lifeShare, ref carry);
        return player.PlayerLife > before ? player.PlayerLife - before : 0;
    }

    /// <summary>Final multiplier on Flask Charges gained from Kills from
    /// <see cref="Stat.UniqueJewelFlaskChargesGainedPlusPctFinalFromKills"/>.</summary>
    public static double KillFlaskChargesMoreMultiplier(IReadOnlyDictionary<uint, int> playerStats)
    {
        int pct = playerStats.GetValueOrDefault(Stat.UniqueJewelFlaskChargesGainedPlusPctFinalFromKills);
        if (pct == 0) return 1.0;
        double mult = Math.Max(0.0, (100.0 + pct) / 100.0);
        return double.IsFinite(mult) ? mult : 1.0;
    }

    /// <summary>Base Flask Charges gained from killing a monster of <paramref name="rarity"/>, scaled by
    /// <see cref="Stat.FlaskChargesGainedFromKillsPlusPctFinalFromUnique"/> and
    /// <see cref="Stat.UniqueJewelFlaskChargesGainedPlusPctFinalFromKills"/>.</summary>
    public static double ScaledKillFlaskCharges(Player player, MonsterRarity rarity, int grantedPct,
        IReadOnlyDictionary<uint, int>? playerStats = null) =>
        ScaledKillFlaskCharges(player, rarity, grantedPct, playerStats, 0);

    /// <summary>The same, with the slain variety's own increase (<see cref="FlaskCharges.SpeciesKillIncrease"/>).
    /// </summary>
    public static double ScaledKillFlaskCharges(Player player, MonsterRarity rarity, int grantedPct,
        IReadOnlyDictionary<uint, int>? playerStats, int speciesPct)
    {
        if (FlaskCharges.FullShortcut) return int.MaxValue;
        var stats = playerStats ?? PlayerStatValues(player);
        long finalPct = Math.Max(0, 100L + stats.GetValueOrDefault(Stat.FlaskChargesGainedFromKillsPlusPctFinalFromUnique));
        return FlaskCharges.KillCharges(rarity, ItemsFor(player).Mods, grantedPct, speciesPct) * (finalPct / 100d)
            * KillFlaskChargesMoreMultiplier(stats);
    }
}
