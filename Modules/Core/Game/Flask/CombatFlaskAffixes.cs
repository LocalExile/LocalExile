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

    /// <summary>Whether a Life Flask's recovery applies instantly due to
    /// <see cref="Stat.LifeFlaskRecoveryIsInstantWhileOnLowLife"/>.</summary>
    public static bool IsLifeFlaskInstantOnLowLife(bool isLifeFlask, uint currentLife, uint maxLife, Func<uint, int> get) =>
        isLifeFlask && get(Stat.LifeFlaskRecoveryIsInstantWhileOnLowLife) != 0
        && FlaskRecovery.LowLife(currentLife, maxLife);

    /// <summary>Whether a Mana Flask's recovery applies instantly due to
    /// <see cref="Stat.ManaFlaskRecoveryIsInstantWhileOnLowMana"/>.</summary>
    public static bool IsManaFlaskInstantOnLowMana(bool isManaFlask, uint currentMana, uint maxMana, Func<uint, int> get) =>
        isManaFlask && maxMana > 0 && (long)currentMana * 2 <= maxMana
        && get(Stat.ManaFlaskRecoveryIsInstantWhileOnLowMana) != 0;

    /// <summary>Applies <see cref="Stat.RecoverPctMaximumLifeOnManaFlaskUse"/> when the player uses a Mana Flask.
    /// Returns the amount of Life recovered.</summary>
    public static uint ApplyRecoverMaxLifeOnManaFlaskUseLocked(Player player, bool isManaFlask, Func<uint, int> character)
    {
        if (!isManaFlask || player.PlayerLife == 0 || player.PlayerMaxLife == 0
            || character(Stat.CannotRecoverLife) != 0)
            return 0;
        int pct = character(Stat.RecoverPctMaximumLifeOnManaFlaskUse);
        if (pct <= 0) return 0;
        uint cap = LifeCap(player);
        if (player.PlayerLife >= cap) return 0;
        uint amount = (uint)Math.Clamp((long)player.PlayerMaxLife * pct / 100, 0, int.MaxValue);
        if (amount == 0) return 0;
        uint next = (uint)Math.Min((long)cap, (long)player.PlayerLife + amount);
        uint gained = next - player.PlayerLife;
        player.PlayerLife = next;
        return gained;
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
}
