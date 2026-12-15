using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal static (bool StaffRedBlue, bool MainHandRedGreen) WeaponSocketMasteryFlags(Player player)
    {
        if (ActiveMainHand(player) is not var (item, type) || type is null) return default;
        bool red = false, green = false, blue = false;
        for (int i = 0; i < item.Sockets.Count; i++)
        {
            switch (item.Sockets[i].Colour)
            {
                case SocketColour.Red: red = true; break;
                case SocketColour.Green: green = true; break;
                case SocketColour.Blue: blue = true; break;
            }
        }
        bool staff = type.Class is "Staff" or "Warstaff";
        return (staff && red && blue, red && green);
    }

    // Mastery effects that read the equipped shield or the reservations, which PassiveBonus does not see.
    static CharacterStats.Bonus WithSlotMasteries(Player player, CharacterStats.Bonus bonus, int shieldEnergyShield,
        Func<uint, int> get)
    {
        // Shield Mastery: "+1% to Critical Strike Multiplier per 10 Maximum Energy Shield on Shield".
        int multiplier = (int)Math.Clamp((long)get(Stat.CriticalMultiplierPlusPctPer10MaxEsOnShield)
            * (Math.Max(0, shieldEnergyShield) / 10), int.MinValue, int.MaxValue);
        // Reservation Mastery: "+1% to all maximum Elemental Resistances if you have Reserved Life and Mana", from the
        // reservation flags the stat sources captured (ItemConditionFlags).
        var flags = player.StatSourcesCache?.Key.Flags;
        bool reserved = flags is not null && !flags.GetValueOrDefault("_while_no_life_is_reserved", true)
            && !flags.GetValueOrDefault("_while_no_mana_reserved", true);
        int maximum = reserved ? get(Stat.AdditionalMaximumAllElementalResistancesPctWithReservedLifeAndMana) : 0;
        // Staff Mastery 4 & Two-Hand Mastery 3 socket-color bonuses.
        int staffLifeMana = get(Stat.MaximumLifeAndManaPlusPctIfRedAndBlueSocketOnStaff);
        int mainArmourEvasion = get(Stat.ArmourAndEvasionPlusPctIfRedAndGreenSocketOnMainHandWeapon);
        int extraLifePct = 0, extraManaPct = 0, extraArmourPct = 0, extraEvasionPct = 0;
        if (staffLifeMana != 0 || mainArmourEvasion != 0)
        {
            var (staffRedBlue, mainRedGreen) = WeaponSocketMasteryFlags(player);
            if (staffRedBlue && staffLifeMana != 0) { extraLifePct += staffLifeMana; extraManaPct += staffLifeMana; }
            if (mainRedGreen && mainArmourEvasion != 0) { extraArmourPct += mainArmourEvasion; extraEvasionPct += mainArmourEvasion; }
        }
        if (multiplier == 0 && maximum == 0
            && extraLifePct == 0 && extraManaPct == 0 && extraArmourPct == 0 && extraEvasionPct == 0)
            return bonus;
        return bonus with
        {
            LifePct = ActorScale.Saturate((long)bonus.LifePct + extraLifePct),
            ManaPct = ActorScale.Saturate((long)bonus.ManaPct + extraManaPct),
            ArmourPct = ActorScale.Saturate((long)bonus.ArmourPct + extraArmourPct),
            EvasionPct = ActorScale.Saturate((long)bonus.EvasionPct + extraEvasionPct),
            CriticalStrikeMultiplier = bonus.CriticalStrikeMultiplier + multiplier,
            SpellCriticalStrikeMultiplier = bonus.SpellCriticalStrikeMultiplier + multiplier,
            FireMaxResistance = bonus.FireMaxResistance + maximum,
            ColdMaxResistance = bonus.ColdMaxResistance + maximum,
            LightningMaxResistance = bonus.LightningMaxResistance + maximum,
        };
    }
}
