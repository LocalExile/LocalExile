/// <summary>The equipped weapon shape that passive conditions depend on (see PassiveBonus), from the item classes:
/// shields, dual wielding, staves/warstaves, bows, claws and the one- and two-handed weapon families.</summary>
public readonly record struct WeaponProfile(bool Shield, bool DualWield, bool Staff, bool Bow, bool DualClaws,
    bool Unarmed = false, bool OneHand = false, bool TwoHand = false, bool Melee = false,
    bool OneHandMelee = false, bool TwoHandMelee = false,
    bool Axe = false, bool Sword = false, bool Mace = false, bool Claw = false, bool Dagger = false, bool Wand = false,
    int Critical = 0, int LocalAttackSpeedPct = 0, int LocalAccuracy = 0)
{
    /// <summary>The .act stance the hands' items select, named as the client names it (0x141e9da30): the main hand's
    /// ItemStances Id, then the off hand's (DaggerOneHandSword, BowQuiver; "" for empty hands). Null when the profile was
    /// not built from the hands (<see cref="AnimationContacts.StanceFor"/> then reads the weapon flags).</summary>
    public string? Stance { get; init; }
}
