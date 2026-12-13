using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal readonly record struct EquippedAltQualityBonus(
        int Life, int Mana, int Strength, int Dexterity, int Intelligence,
        int FireResistance, int ColdResistance, int LightningResistance,
        int AccuracyPct, int ElementalDamagePct, int AreaOfEffectPct)
    {
        public bool AnyArmour => Life != 0 || Mana != 0 || Strength != 0 || Dexterity != 0 || Intelligence != 0
            || FireResistance != 0 || ColdResistance != 0 || LightningResistance != 0;
        public bool AnyGlobal => AnyArmour || AccuracyPct != 0 || ElementalDamagePct != 0 || AreaOfEffectPct != 0;
    }

    sealed record AltQualityCache(PlayerInventories Items, long Changes, HashSet<uint>? Inactive,
        long ExtraModsRevision, bool EnergyBlade, EquippedAltQualityBonus Bonus);
    static readonly RuleTable<Player, AltQualityCache> AltQualityByPlayer = new();

    internal static EquippedAltQualityBonus EquippedAltQuality(Player player)
    {
        var items = ItemsOf(player);
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        long extraRev = GameEvents.ItemExtraMods.Revision;
        bool blade = CurrentEnergyBlade(player) is not null;
        if (AltQualityByPlayer.TryGetValue(player, out var cached)
            && ReferenceEquals(cached.Items, items) && cached.Changes == items.Changes
            && ReferenceEquals(cached.Inactive, inactive) && cached.ExtraModsRevision == extraRev
            && cached.EnergyBlade == blade)
            return cached.Bonus;

        var catalog = ItemsFor(player);
        var mods = catalog.Mods;
        long life = 0, mana = 0, str = 0, dex = 0, intel = 0, fire = 0, cold = 0, lightning = 0;
        long accuracyPct = 0, elementalPct = 0, areaPct = 0;
        foreach (var (row, equipped) in EquipmentForStats(player))
        {
            if (inactive?.Contains(equipped.Id) == true) continue;
            var item = equipped.Item;
            if (item.Quality <= 0 && ItemModStats.LocalValue(item, mods, Stat.LocalItemQualityPlus) <= 0) continue;
            if (row is PlayerInventories.BodyArmour or PlayerInventories.Helmet or PlayerInventories.Gloves
                or PlayerInventories.Boots or PlayerInventories.Offhand1)
            {
                var armour = ItemDefences.AltQuality(item, mods);
                if (armour.Any)
                {
                    life += armour.Life;
                    mana += armour.Mana;
                    str += armour.Strength;
                    dex += armour.Dexterity;
                    intel += armour.Intelligence;
                    fire += armour.FireResistance;
                    cold += armour.ColdResistance;
                    lightning += armour.LightningResistance;
                }
            }
            if (row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1
                && catalog.ByHash(item.TypeHash) is { } type
                && SkillsFor(player).WeaponBase(type.Row) is not null)
            {
                var weapon = ItemWeaponStats.AltQuality(item, mods);
                if (weapon.Any)
                {
                    accuracyPct += weapon.AccuracyPct;
                    elementalPct += weapon.ElementalDamagePct;
                    areaPct += weapon.AreaOfEffectPct;
                }
            }
        }
        var bonus = new EquippedAltQualityBonus(
            ActorScale.Saturate(life), ActorScale.Saturate(mana),
            ActorScale.Saturate(str), ActorScale.Saturate(dex), ActorScale.Saturate(intel),
            ActorScale.Saturate(fire), ActorScale.Saturate(cold), ActorScale.Saturate(lightning),
            ActorScale.Saturate(accuracyPct), ActorScale.Saturate(elementalPct), ActorScale.Saturate(areaPct));
        AltQualityByPlayer.AddOrUpdate(player, new(items, items.Changes, inactive, extraRev, blade, bonus));
        return bonus;
    }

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
        var alt = EquippedAltQuality(player);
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
        int omniRes = 0;
        if (get(Stat.ModifiersToAttributesInsteadApplyToAscendance) != 0)
        {
            var cls = SkillsFor(player).ClassFor(player.Character.ClassRow);
            (omniRes, _) = ComputeOmniscienceBonuses(get,
                ActorScale.Saturate((long)cls.Strength + get(Stat.BaseStrength) + bonus.Strength),
                ActorScale.Saturate((long)cls.Dexterity + get(Stat.BaseDexterity) + bonus.Dexterity),
                ActorScale.Saturate((long)cls.Intelligence + get(Stat.BaseIntelligence) + bonus.Intelligence));
        }
        if (multiplier == 0 && maximum == 0 && omniRes == 0 && !alt.AnyArmour
            && extraLifePct == 0 && extraManaPct == 0 && extraArmourPct == 0 && extraEvasionPct == 0)
            return bonus;
        return bonus with
        {
            Life = ActorScale.Saturate((long)bonus.Life + alt.Life),
            LifePct = ActorScale.Saturate((long)bonus.LifePct + extraLifePct),
            Mana = ActorScale.Saturate((long)bonus.Mana + alt.Mana),
            ManaPct = ActorScale.Saturate((long)bonus.ManaPct + extraManaPct),
            ArmourPct = ActorScale.Saturate((long)bonus.ArmourPct + extraArmourPct),
            EvasionPct = ActorScale.Saturate((long)bonus.EvasionPct + extraEvasionPct),
            Strength = ActorScale.Saturate((long)bonus.Strength + alt.Strength),
            Dexterity = ActorScale.Saturate((long)bonus.Dexterity + alt.Dexterity),
            Intelligence = ActorScale.Saturate((long)bonus.Intelligence + alt.Intelligence),
            FireResistance = ActorScale.Saturate((long)bonus.FireResistance + alt.FireResistance + omniRes),
            ColdResistance = ActorScale.Saturate((long)bonus.ColdResistance + alt.ColdResistance + omniRes),
            LightningResistance = ActorScale.Saturate((long)bonus.LightningResistance + alt.LightningResistance + omniRes),
            CriticalStrikeMultiplier = bonus.CriticalStrikeMultiplier + multiplier,
            SpellCriticalStrikeMultiplier = bonus.SpellCriticalStrikeMultiplier + multiplier,
            FireMaxResistance = bonus.FireMaxResistance + maximum,
            ColdMaxResistance = bonus.ColdMaxResistance + maximum,
            LightningMaxResistance = bonus.LightningMaxResistance + maximum,
        };
    }
}
